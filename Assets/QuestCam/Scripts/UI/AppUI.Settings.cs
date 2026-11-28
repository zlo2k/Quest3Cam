using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace QuestCam.UI
{
    public partial class AppUI
    {
        private RectTransform _settingsList;
        private RectTransform _dropdown;
        private RectTransform _dropdownCard;
        private RectTransform _dropdownList;
        private Text _dropdownTitle;

        private void BuildSettingsScreen(RectTransform root)
        {
            _settingsPanel = UiKit.CreateRect("SettingsPanel", root);
            UiKit.Stretch(_settingsPanel);

            var bg = UiKit.CreatePanel("Bg", _settingsPanel, UiKit.ColorBg);
            UiKit.Stretch(bg.rectTransform);

            var title = UiKit.CreateText("Title", _settingsPanel, "<b>Настройки съёмки</b>", 40,
                TextAnchor.MiddleLeft);
            UiKit.SetAnchoredRect(title.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f),
                new Vector2(36f, -40f), new Vector2(800f, 60f));

            var back = UiKit.CreateButton("Back", _settingsPanel, "← Назад", 30, () => App.CloseOverlay(),
                UiKit.ColorPanelAlt);
            UiKit.SetAnchoredRect((RectTransform)back.transform, new Vector2(1f, 1f), new Vector2(1f, 1f),
                new Vector2(-36f, -40f), new Vector2(200f, 66f));

            var reset = UiKit.CreateButton("Reset", _settingsPanel, "Сбросить", 26, () => App.ResetSettings(),
                UiKit.ColorDanger);
            UiKit.SetAnchoredRect((RectTransform)reset.transform, new Vector2(1f, 1f), new Vector2(1f, 1f),
                new Vector2(-256f, -40f), new Vector2(200f, 66f));

            _settingsList = UiKit.CreateRect("List", _settingsPanel);
            UiKit.SetAnchor(_settingsList, new Vector2(0f, 0f), new Vector2(1f, 1f), new Vector2(36f, 30f),
                new Vector2(-36f, -120f));

            _settingsPanel.gameObject.SetActive(false);
            BuildDropdown(root);
        }

        /// <summary>Rebuilds the settings rows from the app's descriptors (call when values change).</summary>
        public void RefreshSettings()
        {
            if (_settingsList == null || App == null) return;
            for (int i = _settingsList.childCount - 1; i >= 0; i--)
            {
                Destroy(_settingsList.GetChild(i).gameObject);
            }

            var rows = App.GetSettingDescriptors();
            const float rowHeight = 76f;
            const float gap = 12f;
            int columns = rows.Count > 7 ? 2 : 1;
            int rowsPerColumn = Mathf.CeilToInt(rows.Count / (float)columns);

            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                int column = i / rowsPerColumn;
                int rowIndex = i % rowsPerColumn;

                var panel = UiKit.CreatePanel($"Row{i}", _settingsList, new Color(1f, 1f, 1f, 0.045f));
                var rect = panel.rectTransform;
                float columnWidth = 1f / columns;
                rect.anchorMin = new Vector2(column * columnWidth, 1f);
                rect.anchorMax = new Vector2((column + 1) * columnWidth, 1f);
                rect.pivot = new Vector2(0.5f, 1f);
                rect.anchoredPosition = new Vector2(0f, -rowIndex * rowHeight);
                rect.sizeDelta = new Vector2(-gap, rowHeight - 13f);

                var label = UiKit.CreateText("Label", panel.transform, row.Label, 22, TextAnchor.MiddleLeft,
                    UiKit.ColorText);
                UiKit.SetAnchoredRect(label.rectTransform, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                    new Vector2(18f, 0f), new Vector2(300f, 40f));

                string value = row.Options != null && row.Current >= 0 && row.Current < row.Options.Length
                    ? row.Options[row.Current]
                    : "—";
                int captured = i;
                var button = UiKit.CreateButton("Value", panel.transform, value, 22,
                    () => OpenDropdownFor(captured), UiKit.ColorPanelAlt);
                UiKit.SetAnchoredRect((RectTransform)button.transform, new Vector2(1f, 0.5f),
                    new Vector2(1f, 0.5f), new Vector2(-12f, 0f), new Vector2(330f, 52f));

                var arrow = UiKit.CreateText("Arrow", button.transform, "▾", 22, TextAnchor.MiddleRight,
                    UiKit.ColorTextDim);
                UiKit.SetAnchoredRect(arrow.rectTransform, new Vector2(1f, 0.5f), new Vector2(1f, 0.5f),
                    new Vector2(-16f, 0f), new Vector2(34f, 40f));
            }
        }

        private void OpenDropdownFor(int rowIndex)
        {
            var rows = App.GetSettingDescriptors();
            if (rowIndex < 0 || rowIndex >= rows.Count) return;
            var row = rows[rowIndex];
            ShowDropdown(row.Label, row.Options, row.Current, row.Apply);
        }

        private void BuildDropdown(RectTransform root)
        {
            _dropdown = UiKit.CreateRect("Dropdown", root);
            UiKit.Stretch(_dropdown);

            var backdrop = _dropdown.gameObject.AddComponent<UnityEngine.UI.Image>();
            backdrop.color = new Color(0f, 0f, 0f, 0.65f);
            var backdropButton = _dropdown.gameObject.AddComponent<UnityEngine.UI.Button>();
            backdropButton.transition = UnityEngine.UI.Selectable.Transition.None;
            backdropButton.onClick.AddListener(HideDropdown);

            _dropdownCard = UiKit.CreateRect("Card", _dropdown);
            var cardBg = _dropdownCard.gameObject.AddComponent<UnityEngine.UI.Image>();
            cardBg.color = UiKit.ColorPanel;

            _dropdownTitle = UiKit.CreateText("Title", _dropdownCard, "", 28, TextAnchor.MiddleLeft,
                UiKit.ColorText);
            UiKit.SetAnchoredRect(_dropdownTitle.rectTransform, new Vector2(0f, 1f), new Vector2(1f, 1f),
                new Vector2(24f, -58f), new Vector2(-24f, -8f));

            _dropdownList = UiKit.CreateRect("List", _dropdownCard);
            UiKit.SetAnchor(_dropdownList, Vector2.zero, Vector2.one, new Vector2(16f, 16f),
                new Vector2(-16f, -72f));

            _dropdown.gameObject.SetActive(false);
        }

        public void ShowDropdown(string title, string[] options, int selected, Action<int> onPick)
        {
            if (_dropdown == null || options == null || options.Length == 0) return;

            for (int i = _dropdownList.childCount - 1; i >= 0; i--)
            {
                Destroy(_dropdownList.GetChild(i).gameObject);
            }

            const int rowsPerColumn = 6;
            int columns = Mathf.Max(1, Mathf.CeilToInt(options.Length / (float)rowsPerColumn));
            int rows = Mathf.Min(rowsPerColumn, options.Length);
            const float cellWidth = 420f;
            const float cellHeight = 66f;
            const float gap = 10f;

            float cardWidth = columns * cellWidth + (columns - 1) * gap + 32f;
            float cardHeight = rows * cellHeight + (rows - 1) * gap + 100f;
            _dropdownCard.sizeDelta = new Vector2(cardWidth, cardHeight);
            _dropdownCard.anchoredPosition = Vector2.zero;
            _dropdownCard.pivot = new Vector2(0.5f, 0.5f);
            _dropdownCard.anchorMin = new Vector2(0.5f, 0.5f);
            _dropdownCard.anchorMax = new Vector2(0.5f, 0.5f);

            _dropdownTitle.text = title;

            for (int i = 0; i < options.Length; i++)
            {
                int column = i / rowsPerColumn;
                int row = i % rowsPerColumn;
                int captured = i;
                bool isSelected = i == selected;

                var button = UiKit.CreateButton($"Option{i}", _dropdownList, options[i], 25, () =>
                {
                    HideDropdown();
                    onPick?.Invoke(captured);
                }, isSelected ? UiKit.ColorAccentSoft : UiKit.ColorPanelAlt);

                var rt = (RectTransform)button.transform;
                rt.anchorMin = new Vector2(0f, 1f);
                rt.anchorMax = new Vector2(0f, 1f);
                rt.pivot = new Vector2(0f, 1f);
                rt.anchoredPosition = new Vector2(column * (cellWidth + gap), -row * (cellHeight + gap));
                rt.sizeDelta = new Vector2(cellWidth, cellHeight);

                if (isSelected)
                {
                    var check = UiKit.CreateText("Check", rt, "✓", 26, TextAnchor.MiddleLeft, UiKit.ColorText);
                    UiKit.SetAnchoredRect(check.rectTransform, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                        new Vector2(16f, 0f), new Vector2(30f, 40f));
                }
            }

            _dropdown.SetAsLastSibling();
            _dropdown.gameObject.SetActive(true);
            Canvas.sortingOrder = 30;
        }

        public void HideDropdown()
        {
            if (_dropdown == null) return;
            _dropdown.gameObject.SetActive(false);
            Canvas.sortingOrder = Current == Screen.Viewer ? 11 : 10;
        }

        public bool IsDropdownOpen => _dropdown != null && _dropdown.gameObject.activeSelf;

        /// <summary>Opens the dropdown of a settings row (used by the automated UI check).</summary>
        public void ShowDropdownForRow(int rowIndex) => OpenDropdownFor(rowIndex);
    }
}
