using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace QuestCam
{
    /// <summary>
    /// Injects the ISO/Spherical-Video-V2 `st3d` box into the video sample entry of an MP4 so
    /// external players can auto-detect the stereo layout (SBS / over-under).
    ///
    /// Android's MediaMuxer usually writes `moov` *before* `mdat` (faststart), so inserting a box
    /// shifts every chunk offset: all `stco`/`co64` entries are patched by the same delta and the
    /// file is rewritten. If `moov` happens to be the last box, the patch is done in place.
    /// </summary>
    public static class Mp4StereoMetadata
    {
        private const int St3dBoxBytes = 16; // size(4) + 'st3d'(4) + version/flags(4) + stereo_mode(1) + pad(3)

        private readonly struct Box
        {
            public readonly long Offset;
            public readonly long Size;
            public readonly string Type;

            public Box(long offset, long size, string type)
            {
                Offset = offset;
                Size = size;
                Type = type;
            }
        }

        public static bool Apply(string path, StereoLayout layout)
        {
            if (!layout.IsStereo()) return false;
            byte mode = layout == StereoLayout.SideBySide ? (byte)2 : (byte)1;

            var boxes = new List<Box>();
            using (var scan = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                long pos = 0;
                long length = scan.Length;
                while (pos + 8 <= length)
                {
                    scan.Position = pos;
                    var header = new byte[16];
                    if (scan.Read(header, 0, 8) != 8) break;
                    long size = ReadUInt32(header, 0);
                    string type = Encoding.ASCII.GetString(header, 4, 4);
                    if (size == 1)
                    {
                        if (scan.Read(header, 8, 8) != 8) break;
                        size = (long)((ulong)ReadUInt32(header, 8) << 32 | ReadUInt32(header, 12));
                    }
                    else if (size == 0)
                    {
                        size = length - pos;
                    }
                    if (size < 8 || pos + size > length) break;
                    boxes.Add(new Box(pos, size, type));
                    pos += size;
                }
            }

            int moovIndex = boxes.FindIndex(b => b.Type == "moov");
            if (moovIndex < 0) return false;
            var moov = boxes[moovIndex];

            byte[] moovBytes = new byte[moov.Size];
            using (var read = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                read.Position = moov.Offset;
                ReadExactly(read, moovBytes, 0, moovBytes.Length);
            }

            if (ContainsSt3d(moovBytes))
            {
                return true;
            }

            var patched = PatchContainer(moovBytes, mode);
            if (patched == null)
            {
                Debug.LogWarning("[QuestCam] st3d patch: video sample entry not found");
                return false;
            }

            long delta = patched.Length - moovBytes.Length;
            bool mediaAfterMoov = false;
            for (int i = moovIndex + 1; i < boxes.Count; i++)
            {
                if (boxes[i].Type == "mdat") mediaAfterMoov = true;
            }

            if (mediaAfterMoov)
            {
                PatchChunkOffsets(patched, (int)delta);
                RewriteFile(path, boxes, moovIndex, patched);
            }
            else
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                fs.Position = moov.Offset;
                fs.Write(patched, 0, patched.Length);
                fs.SetLength(moov.Offset + patched.Length);
                fs.Flush();
            }
            return true;
        }

        private static void RewriteFile(string path, List<Box> boxes, int moovIndex, byte[] patchedMoov)
        {
            string temp = path + ".tmp";
            using (var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var target = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[1 << 20];
                for (int i = 0; i < boxes.Count; i++)
                {
                    var box = boxes[i];
                    if (i == moovIndex)
                    {
                        target.Write(patchedMoov, 0, patchedMoov.Length);
                        continue;
                    }

                    source.Position = box.Offset;
                    long remaining = box.Size;
                    while (remaining > 0)
                    {
                        int chunk = (int)Math.Min(buffer.Length, remaining);
                        int read = source.Read(buffer, 0, chunk);
                        if (read <= 0) throw new EndOfStreamException();
                        target.Write(buffer, 0, read);
                        remaining -= read;
                    }
                }
            }

            File.Delete(path);
            File.Move(temp, path);
        }

        private static bool ContainsSt3d(byte[] box) => IndexOf(box, Encoding.ASCII.GetBytes("st3d")) >= 0;

        private static int IndexOf(byte[] haystack, byte[] needle)
        {
            for (int i = 0; i + needle.Length <= haystack.Length; i++)
            {
                bool match = true;
                for (int j = 0; j < needle.Length; j++)
                {
                    if (haystack[i + j] != needle[j]) { match = false; break; }
                }
                if (match) return i;
            }
            return -1;
        }

        private static readonly HashSet<string> ContainerTypes = new() { "moov", "trak", "mdia", "minf", "stbl" };

        private static readonly HashSet<string> VisualSampleEntries = new()
        {
            "hvc1", "hev1", "avc1", "avc3", "mp4v", "av01"
        };

        /// <summary>Recursively rebuilds container boxes, adding st3d to the video sample entry.</summary>
        private static byte[] PatchContainer(byte[] box, byte mode)
        {
            if (box.Length < 16) return null;
            long size = ReadUInt32(box, 0);
            if (size != box.Length) return null;
            string type = Encoding.ASCII.GetString(box, 4, 4);

            if (type == "stsd")
            {
                int entryCount = (int)ReadUInt32(box, 12);
                int offset = 16;
                using var rebuilt = new MemoryStream();
                var prefix = new byte[16];
                Array.Copy(box, prefix, 16);
                rebuilt.Write(prefix, 0, 16);

                bool inserted = false;
                for (int i = 0; i < entryCount && offset + 8 <= box.Length; i++)
                {
                    long entrySize = ReadUInt32(box, offset);
                    if (entrySize < 8 || offset + entrySize > box.Length) return null;
                    string entryType = Encoding.ASCII.GetString(box, offset + 4, 4);
                    var entry = new byte[entrySize];
                    Array.Copy(box, offset, entry, 0, entrySize);

                    if (!inserted && VisualSampleEntries.Contains(entryType) && !ContainsSt3d(entry))
                    {
                        var grown = new byte[entrySize + St3dBoxBytes];
                        Array.Copy(entry, 0, grown, 0, entrySize);
                        WriteSt3d(grown, (int)entrySize, mode);
                        WriteUInt32(grown, 0, (uint)grown.Length);
                        entry = grown;
                        inserted = true;
                    }

                    rebuilt.Write(entry, 0, entry.Length);
                    offset += (int)entrySize;
                }

                if (!inserted) return null;
                var result = rebuilt.ToArray();
                WriteUInt32(result, 0, (uint)result.Length);
                return result;
            }

            if (!ContainerTypes.Contains(type)) return null;

            using var output = new MemoryStream();
            var header = new byte[8];
            Array.Copy(box, header, 8);
            output.Write(header, 0, 8);

            int cursor = 8;
            while (cursor + 8 <= box.Length)
            {
                long childSize = ReadUInt32(box, cursor);
                if (childSize < 8 || cursor + childSize > box.Length) break;
                var child = new byte[childSize];
                Array.Copy(box, cursor, child, 0, childSize);
                var patchedChild = PatchContainer(child, mode);
                var toWrite = patchedChild ?? child;
                output.Write(toWrite, 0, toWrite.Length);
                cursor += (int)childSize;
            }

            var bytes = output.ToArray();
            if (bytes.Length == box.Length) return null;
            WriteUInt32(bytes, 0, (uint)bytes.Length);
            return bytes;
        }

        /// <summary>Adds <paramref name="delta"/> to every chunk offset (stco / co64) in the moov box.</summary>
        private static void PatchChunkOffsets(byte[] box, int delta)
        {
            if (box.Length < 8) return;
            long size = ReadUInt32(box, 0);
            if (size <= 8 || size > box.Length) return;
            string type = Encoding.ASCII.GetString(box, 4, 4);

            if (type == "stco")
            {
                int count = (int)ReadUInt32(box, 12);
                int offset = 16;
                for (int i = 0; i < count && offset + 4 <= box.Length; i++, offset += 4)
                {
                    uint value = ReadUInt32(box, offset);
                    WriteUInt32(box, offset, value + (uint)delta);
                }
                return;
            }

            if (type == "co64")
            {
                int count = (int)ReadUInt32(box, 12);
                int offset = 16;
                for (int i = 0; i < count && offset + 8 <= box.Length; i++, offset += 8)
                {
                    ulong value = (ulong)ReadUInt32(box, offset) << 32 | ReadUInt32(box, offset + 4);
                    value += (ulong)delta;
                    WriteUInt32(box, offset, (uint)(value >> 32));
                    WriteUInt32(box, offset + 4, (uint)value);
                }
                return;
            }

            if (!ContainerTypes.Contains(type) && type != "stsd") return;

            int headerSize = type == "stsd" ? 16 : 8;
            int cursor = headerSize;
            while (cursor + 8 <= box.Length)
            {
                long childSize = ReadUInt32(box, cursor);
                if (childSize < 8 || cursor + childSize > box.Length) break;
                var child = new byte[childSize];
                Array.Copy(box, cursor, child, 0, childSize);
                PatchChunkOffsets(child, delta);
                // Patched in place on the copy, so write it back into the parent buffer.
                Array.Copy(child, 0, box, cursor, childSize);
                cursor += (int)childSize;
            }
        }

        private static void WriteSt3d(byte[] target, int offset, byte mode)
        {
            WriteUInt32(target, offset, St3dBoxBytes);
            Encoding.ASCII.GetBytes("st3d").CopyTo(target, offset + 4);
            target[offset + 12] = mode;
        }

        private static uint ReadUInt32(byte[] buffer, int offset) =>
            (uint)(buffer[offset] << 24 | buffer[offset + 1] << 16 | buffer[offset + 2] << 8 | buffer[offset + 3]);

        private static void WriteUInt32(byte[] buffer, int offset, uint value)
        {
            buffer[offset] = (byte)(value >> 24);
            buffer[offset + 1] = (byte)(value >> 16);
            buffer[offset + 2] = (byte)(value >> 8);
            buffer[offset + 3] = (byte)value;
        }

        private static void ReadExactly(Stream stream, byte[] buffer, int offset, int count)
        {
            int read = 0;
            while (read < count)
            {
                int n = stream.Read(buffer, offset + read, count - read);
                if (n <= 0) throw new EndOfStreamException();
                read += n;
            }
        }
    }
}
