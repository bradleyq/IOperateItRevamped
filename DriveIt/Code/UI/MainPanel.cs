using AlgernonCommons.Translation;
using AlgernonCommons.UI;
using AlgernonCommons.Utils;
using ColossalFramework.UI;
using DriveIt.Utils;
using DriveIt.Settings;
using System;
using System.Collections.Generic;
using UnifiedUI.GUI;
using UnityEngine;

namespace DriveIt.UI
{
    public class MainPanel : MonoBehaviour
    {

        public static MainPanel instance { get; private set; }
        public UIPanel Panel { get; set; }
        public UIPanel TrailerPanel { get; private set; }
        public UIButton GetMainButton() => _mainBtn ?? UUISupport.UUIButton as UIButton;

        private const float Margin = 10f;
        private const float VehicleRowHeight = 40f;
        private const float ListWidth = 400f;
        private const float ListHeight = 350f;
        private const float PanelWidth = 800f;

        private UIButton _mainBtn;
        private DriveSelectTool _positionSelect;
        private UIButton _spawnBtn;
        private UIButton _respawnBtn;
        private UICheckBox _trailerBox;
        internal UIList _vehicleList;
        internal UIList _trailerList;
        private PreviewPanel _previewPanel;
        private PreviewPanel _trailerPreviewPanel;

        // Sort mode for the selection lists (shared by the vehicle and trailer lists).
        private VehicleSortMode _sortMode = VehicleSortMode.PrefabOrder;
        private UIButton _sortBtnPrefab;
        private UIButton _sortBtnAlpha;
        private UIButton _sortBtnAI;

        // Current UI selections. Pushed to DriveController only when Spawn is clicked.
        private VehicleInfo _selectedVehicle;
        private Color _selectedColor;
        private bool _selectedSetColor;
        private VehicleInfo _selectedTrailer;
        private Color _selectedTrailerColor;
        private bool _selectedTrailerSetColor;

        private void Awake()
        {
            instance = this;
            _selectedVehicle = null;
            _selectedColor = default;
            _selectedSetColor = false;
            _selectedTrailer = null;
            _selectedTrailerColor = default;
            _selectedTrailerSetColor = false;
            #region Main Panel
            Panel = CreateBasePanel();

            var currentY = Margin;

            // Sort buttons; the sort mode is shared by the vehicle and trailer lists.
            _sortBtnPrefab = AddSortButton(Panel, Margin, currentY, DriveCommon.TEX_SORT_ICON_PREFAB, Translations.Translate(DriveCommon.TK_SORTBTN_PREFAB_TOOLTIP), VehicleSortMode.PrefabOrder);
            _sortBtnAlpha = AddSortButton(Panel, Margin + 45f, currentY, DriveCommon.TEX_SORT_ICON_ALPHA, Translations.Translate(DriveCommon.TK_SORTBTN_ALPHA_TOOLTIP), VehicleSortMode.Alphabetical);
            _sortBtnAI = AddSortButton(Panel, Margin + 90f, currentY, DriveCommon.TEX_SORT_ICON_AI, Translations.Translate(DriveCommon.TK_SORTBTN_AI_TOOLTIP), VehicleSortMode.VehicleAI);
            UpdateSortButtons();

            currentY += 40f + Margin;

            _vehicleList = UIList.AddUIList<MainPanelRow>(Panel, Margin, currentY, ListWidth, ListHeight, VehicleRowHeight);
            _vehicleList.Data = BuildVehicleData(trailers: false, _sortMode);
            _vehicleList.EventSelectionChanged += (component, obj) =>
            {
                if (Panel.isVisible && obj is uint index)
                {
                    UpdateListEvent(index);
                }
            };

            _previewPanel = Panel.AddUIComponent<PreviewPanel>();
            _previewPanel.relativePosition = new Vector2(Margin + _vehicleList.width + Margin, currentY);
            _previewPanel.EventColorChanged += color =>
            {
                _selectedColor = color;
                _selectedSetColor = true;
            };

            currentY += _vehicleList.height + Margin;

            _spawnBtn = UIButtons.AddButton(Panel, 50f, currentY, Translations.Translate(DriveCommon.TK_SPAWNBTN_TEXT), 200f, 40f);
            _spawnBtn.isEnabled = false;
            _spawnBtn.playAudioEvents = true;
            _spawnBtn.eventClick += SpawnBtnClickEvent;
            _spawnBtn.tooltip = Translations.Translate(DriveCommon.TK_SPAWNBTN_TOOLTIP);

            _respawnBtn = UIButtons.AddButton(Panel, 300f, currentY, Translations.Translate(DriveCommon.TK_RESPAWNBTN_TEXT), 200f, 40f);
            _respawnBtn.isEnabled = false;
            _respawnBtn.playAudioEvents = true;
            _respawnBtn.eventClick += RespawnBtnClickEvent;
            _respawnBtn.tooltip = Translations.Translate(DriveCommon.TK_RESPAWNBTN_TOOLTIP);

            _trailerBox = UICheckBoxes.AddLabelledCheckBox(Panel, 550f, currentY + 10f, Translations.Translate(DriveCommon.TK_TRAILERBOX_TEXT), 20f, 1.0f);
            _trailerBox.isEnabled = true;
            _trailerBox.playAudioEvents = true;
            _trailerBox.eventCheckChanged += TrailerBoxToggleEvent;
            _trailerBox.tooltip = Translations.Translate(DriveCommon.TK_TRAILERBOX_TOOLTIP);

            Panel.height = currentY + _spawnBtn.height + Margin;

            Panel.eventVisibilityChanged += (component, vis) =>
            {
                if ((bool)vis && _vehicleList.SelectedIndex >= 0)
                {
                    UpdateListEvent((uint)_vehicleList.SelectedItem);
                }
                RefreshButtons();
                UpdateTrailerPanelVisibility();
            };
            Panel.eventPositionChanged += (component, pos) => PositionTrailerPanel();
            Panel.Hide();
            #endregion

            #region Trailer Panel
            TrailerPanel = CreateBasePanel();

            _trailerList = UIList.AddUIList<MainPanelRow>(TrailerPanel, Margin, Margin, ListWidth, ListHeight, VehicleRowHeight);
            _trailerList.Data = BuildVehicleData(trailers: true, _sortMode);
            _trailerList.EventSelectionChanged += (component, obj) =>
            {
                if (TrailerPanel.isVisible && obj is uint index)
                {
                    UpdateTrailerListEvent(index);
                }
            };

            _trailerPreviewPanel = TrailerPanel.AddUIComponent<PreviewPanel>();
            _trailerPreviewPanel.relativePosition = new Vector2(Margin + _trailerList.width + Margin, Margin);
            _trailerPreviewPanel.EventColorChanged += color =>
            {
                _selectedTrailerColor = color;
                _selectedTrailerSetColor = true;
            };

            TrailerPanel.height = Margin + ListHeight + Margin;
            TrailerPanel.eventVisibilityChanged += (component, vis) =>
            {
                if ((bool)vis && _trailerList.SelectedIndex >= 0)
                {
                    UpdateTrailerListEvent((uint)_trailerList.SelectedItem);
                }
            };
            TrailerPanel.Hide();
            #endregion

            if (ModSupport.FoundUUI)
            {
                UUISupport.UUIRegister();
                return;
            }

            #region Main Button
            float x = ModSettings.MainButtonPos.x, y = ModSettings.MainButtonPos.y;
            if (x < 0f || y < 0f)
            {
                var escbutton = UIView.GetAView().FindUIComponent("Esc");
                x = escbutton.absolutePosition.x;
                y = escbutton.absolutePosition.y + escbutton.height * 1.5f;

                ModSettings.MainButtonPos = new Vector2(x, y);
            }
            _mainBtn = UIView.GetAView().AddUIComponent(typeof(UIButton)) as UIButton;
            DriveCommon.FormatDriveButton(_mainBtn);
            _mainBtn.name = "MainButton";
            _mainBtn.tooltip = Translations.Translate(DriveCommon.TK_MAINPANELBTN_TOOLTIP);
            _mainBtn.absolutePosition = new Vector3(x, y);
            _mainBtn.eventClick += (_, m) =>
            {
                Panel.absolutePosition = new Vector3(_mainBtn.absolutePosition.x +
                    (_mainBtn.absolutePosition.x < Screen.height / 2f ? _mainBtn.width - 10f : -Panel.width + 10f),
                                                           _mainBtn.absolutePosition.y +
                (_mainBtn.absolutePosition.y < Screen.height / 2f ? _mainBtn.height - 15f : -Panel.height + 15f));
                Panel.isVisible = !Panel.isVisible;
            };

            //drag
            var mainBtn_drag = _mainBtn.AddUIComponent<UIDragHandle>();
            mainBtn_drag.name = _mainBtn.name + "_drag";
            mainBtn_drag.size = _mainBtn.size;
            mainBtn_drag.relativePosition = Vector3.zero;
            mainBtn_drag.target = _mainBtn;
            mainBtn_drag.transform.parent = _mainBtn.transform;
            mainBtn_drag.eventMouseDown += (_, p) => Panel.isVisible = false;
            mainBtn_drag.eventMouseUp += (_, p) => { ModSettings.MainButtonPos = _mainBtn.absolutePosition; ModSettings.Save(); };
            #endregion
        }

        private void OnDestroy()
        {
            if (_spawnBtn != null) _spawnBtn.eventClick -= SpawnBtnClickEvent;
            if (_respawnBtn != null) _respawnBtn.eventClick -= RespawnBtnClickEvent;
            if (_trailerBox != null) _trailerBox.eventCheckChanged -= TrailerBoxToggleEvent;
            if (Panel != null) Destroy(Panel.gameObject);
            if (TrailerPanel != null) Destroy(TrailerPanel.gameObject);
            if (GetMainButton() != null) Destroy(GetMainButton());
            if (_positionSelect != null) Destroy(_positionSelect);
        }

        public bool OnEsc()
        {
            if (_positionSelect)
            {
                ToolsModifierControl.toolController.CurrentTool = ToolsModifierControl.GetTool<DefaultTool>();
                ToolsModifierControl.SetTool<DefaultTool>();
                Destroy(_positionSelect);
                _positionSelect = null;
            }

            return HideUI();
        }

        private bool HideUI()
        {
            if (Panel.isVisible)
            {
                Panel.Hide(); // Trailer panel follows via the visibility event.
                if (ModSupport.FoundUUI)
                {
                    (GetMainButton() as ButtonBase).IsActive = false;
                }
                return true;
            }
            return false;
        }

        private static UIPanel CreateBasePanel()
        {
            UIPanel panel = UIView.GetAView().AddUIComponent(typeof(UIPanel)) as UIPanel;
            panel.autoLayout = false;
            panel.canFocus = true;
            panel.isInteractive = true;
            panel.atlas = UITextures.InGameAtlas;
            panel.backgroundSprite = "UnlockingPanel2";
            panel.width = PanelWidth;
            return panel;
        }

        private static bool IsTrailer(VehicleInfo info)
        {
            return info.name.ToLower().Contains("trailer") || info.m_vehicleAI is CarTrailerAI;
        }

        private static FastList<object> BuildVehicleData(bool trailers, VehicleSortMode mode)
        {
            var entries = new List<VehicleEntry>();
            for (uint i = 0; i < PrefabCollection<VehicleInfo>.PrefabCount(); i++)
            {
                var info = PrefabCollection<VehicleInfo>.GetPrefab(i);
                if (info != null && IsTrailer(info) == trailers && DriveCommon.IsValidPrefab(info))
                {
                    entries.Add(new VehicleEntry
                    {
                        Index = i,
                        // Sort by the same title the row displays, so the list order matches what the player sees.
                        Title = info.GetUncheckedLocalizedTitle(),
                        AiType = info.m_vehicleAI != null ? info.m_vehicleAI.GetType().Name : string.Empty,
                    });
                }
            }

            switch (mode)
            {
                case VehicleSortMode.PrefabOrder:
                    entries.Sort((a, b) => a.Index.CompareTo(b.Index));
                    break;
                case VehicleSortMode.VehicleAI:
                    // Group by vehicle AI class, alphabetical within each group.
                    entries.Sort((a, b) =>
                    {
                        int byType = string.Compare(a.AiType, b.AiType, StringComparison.Ordinal);
                        return byType != 0 ? byType : string.Compare(a.Title, b.Title, StringComparison.CurrentCultureIgnoreCase);
                    });
                    break;
                default:
                    entries.Sort((a, b) => string.Compare(a.Title, b.Title, StringComparison.CurrentCultureIgnoreCase));
                    break;
            }

            var data = new FastList<object>();
            foreach (var entry in entries)
            {
                data.Add(entry.Index);
            }
            return data;
        }

        private UIButton AddSortButton(UIComponent parent, float x, float y, string iconSprite, string tooltip, VehicleSortMode mode)
        {
            UIButton button = parent.AddUIComponent<UIButton>();
            DriveCommon.FormatButton(button);
            button.normalFgSprite = iconSprite;
            button.relativePosition = new Vector2(x, y);
            button.tooltip = tooltip;
            button.eventClick += (component, eventParam) => SetSortMode(mode);
            return button;
        }

        private void SetSortMode(VehicleSortMode mode)
        {
            if (_sortMode == mode)
            {
                return;
            }
            _sortMode = mode;
            UpdateSortButtons();

            // Re-sort both lists, restoring the current selections.
            object vehicleSelection = _vehicleList.SelectedIndex >= 0 ? _vehicleList.SelectedItem : null;
            object trailerSelection = _trailerList.SelectedIndex >= 0 ? _trailerList.SelectedItem : null;

            _vehicleList.Data = BuildVehicleData(trailers: false, _sortMode);
            _trailerList.Data = BuildVehicleData(trailers: true, _sortMode);

            if (vehicleSelection is uint vehicleIndex)
            {
                _vehicleList.FindItem<uint>(vehicleIndex);
            }
            if (trailerSelection is uint trailerIndex)
            {
                _trailerList.FindItem<uint>(trailerIndex);
            }
        }

        private void UpdateSortButtons()
        {
            _sortBtnPrefab.normalBgSprite = _sortMode == VehicleSortMode.PrefabOrder ? DriveCommon.TEX_BUTTON_BG_PRESSED : DriveCommon.TEX_BUTTON_BG;
            _sortBtnAlpha.normalBgSprite = _sortMode == VehicleSortMode.Alphabetical ? DriveCommon.TEX_BUTTON_BG_PRESSED : DriveCommon.TEX_BUTTON_BG;
            _sortBtnAI.normalBgSprite = _sortMode == VehicleSortMode.VehicleAI ? DriveCommon.TEX_BUTTON_BG_PRESSED : DriveCommon.TEX_BUTTON_BG;
        }

        // Sort modes for the vehicle/trailer selection lists.
        private enum VehicleSortMode
        {
            PrefabOrder,
            Alphabetical,
            VehicleAI,
        }

        private struct VehicleEntry
        {
            public uint Index;
            public string Title;
            public string AiType;
        }

        private static void GetSpawnColor(VehicleInfo info, out Color color, out bool setColor)
        {
            if (info.name == "Forest Forwarder 01") // The Forest Forwarder has blinking alpha set for some reason
            {
                color = info.m_color0;
                color.a = 0;
                setColor = true;
            }
            else
            {
                color = default;
                setColor = false;
            }
        }

        private void RefreshButtons()
        {
            bool hasVehicle = _selectedVehicle != null;
            _spawnBtn.isEnabled = hasVehicle;
            _respawnBtn.isEnabled = DriveController.instance != null && DriveController.instance.HasLastSpawn();
        }

        private void UpdateListEvent(uint index)
        {
            VehicleInfo info = PrefabCollection<VehicleInfo>.GetPrefab(index);
            if (info == null)
            {
                return;
            }

            if (info != _selectedVehicle)
            {
                _selectedVehicle = info;
                GetSpawnColor(info, out _selectedColor, out _selectedSetColor);
            }
            _previewPanel.SetTarget(info, _selectedColor, _selectedSetColor);
            RefreshButtons();
        }

        private void UpdateTrailerListEvent(uint index)
        {
            VehicleInfo info = PrefabCollection<VehicleInfo>.GetPrefab(index);
            if (info == null)
            {
                return;
            }

            if (info != _selectedTrailer)
            {
                _selectedTrailer = info;
                GetSpawnColor(info, out _selectedTrailerColor, out _selectedTrailerSetColor);
            }
            _trailerPreviewPanel.SetTarget(info, _selectedTrailerColor, _selectedTrailerSetColor);
        }

        /// <summary>
        /// Mirrors an in-world vehicle (and its trailer, if any) into the UI: both lists scroll to and select the
        /// prefabs, the previews and spawn colors match the world vehicle, and the trailer box reflects whether it has one.
        /// </summary>
        public void SelectFromWorld(VehicleInfo info, Color color, VehicleInfo trailerInfo, Color trailerColor)
        {
            if (info == null)
            {
                return;
            }

            // Selecting a list item can fire the selection events, which reset colors to defaults.
            // Apply the world state afterwards so it wins.
            color.a = 0.0f; // Make sure blinking is not set.
            _vehicleList.FindItem<uint>((uint)info.m_prefabDataIndex);
            _selectedVehicle = info;
            _selectedColor = color;
            _selectedSetColor = true;
            _previewPanel.SetTarget(info, _selectedColor, _selectedSetColor);

            if (trailerInfo != null)
            {
                trailerColor.a = 0.0f;
                _trailerList.FindItem<uint>((uint)trailerInfo.m_prefabDataIndex);
                _selectedTrailer = trailerInfo;
                _selectedTrailerColor = trailerColor;
                _selectedTrailerSetColor = true;
                _trailerPreviewPanel.SetTarget(trailerInfo, _selectedTrailerColor, _selectedTrailerSetColor);
            }
            _trailerBox.isChecked = trailerInfo != null;

            RefreshButtons();
        }

        private void UpdateTrailerPanelVisibility()
        {
            if (TrailerPanel == null)
            {
                return;
            }

            if (Panel.isVisible && _trailerBox.isChecked)
            {
                PositionTrailerPanel();
                TrailerPanel.Show();
                TrailerPanel.BringToFront();
            }
            else
            {
                TrailerPanel.Hide();
            }
        }

        // Docks the trailer panel below the main panel, or above it if there is no room below.
        private void PositionTrailerPanel()
        {
            if (TrailerPanel == null || Panel == null)
            {
                return;
            }

            float screenHeight = UIView.GetAView().GetScreenResolution().y;
            Vector3 mainPos = Panel.absolutePosition;
            float below = mainPos.y + Panel.height;
            float y = below + TrailerPanel.height <= screenHeight ? below : mainPos.y - TrailerPanel.height;
            TrailerPanel.absolutePosition = new Vector3(mainPos.x, Mathf.Max(0f, y));
        }

        private void PushSelectionToController()
        {
            DriveController controller = DriveController.instance;
            controller.UpdateVehicleInfo(_selectedVehicle);
            controller.UpdateColor(_selectedColor, _selectedSetColor);

            bool useTrailer = _trailerBox.isChecked && _selectedTrailer != null;
            controller.UpdateVehicleInfoAlt(useTrailer ? _selectedTrailer : null);
            controller.UpdateColorAlt(useTrailer ? _selectedTrailerColor : default, useTrailer && _selectedTrailerSetColor);
        }

        private void BeginPositionSelect()
        {
            if (_positionSelect == null)
            {
                if (!ToolsModifierControl.toolController.gameObject.GetComponent<DriveSelectTool>())
                {
                    ToolsModifierControl.toolController.gameObject.AddComponent<DriveSelectTool>();
                }
                _positionSelect = ToolsModifierControl.toolController.gameObject.GetComponent<DriveSelectTool>();
                ToolsModifierControl.toolController.CurrentTool = _positionSelect;
                ToolsModifierControl.SetTool<DriveSelectTool>();
            }
        }

        private void SpawnBtnClickEvent(UIComponent component, UIMouseEventParameter eventParam)
        {
            if (_selectedVehicle == null)
            {
                RefreshButtons();
                return;
            }

            PushSelectionToController();

            if (DriveController.instance.enabled)
            {
                DriveController.instance.StartDriving(Vector3.zero, Quaternion.identity);
            }
            else
            {
                BeginPositionSelect();
            }
            HideUI();
        }

        private void RespawnBtnClickEvent(UIComponent component, UIMouseEventParameter eventParam)
        {
            DriveController controller = DriveController.instance;
            if (!controller.HasLastSpawn())
            {
                RefreshButtons();
                return;
            }

            if (controller.enabled)
            {
                // Swap the current vehicle for the last spawned one, in place.
                controller.Respawn();
            }
            else
            {
                // Queue the last spawned vehicles, then let the user pick a location.
                controller.LoadLastSpawn();
                BeginPositionSelect();
            }
            HideUI();
        }

        private void TrailerBoxToggleEvent(UIComponent component, bool value)
        {
            UpdateTrailerPanelVisibility();
        }

        public void LocaleChanged()
        {
            OnDestroy();
            Awake();
        }

        // <copyright file="VehicleSelectionRow.cs" company="algernon (K. Algernon A. Sheppard)">
        // Copyright (c) algernon (K. Algernon A. Sheppard). All rights reserved.
        // Licensed under the MIT license. See LICENSE.txt file in the project root for full license information.
        // </copyright>
        /// <summary>
        /// UIList row item for vehicle prefabs.
        /// </summary>
        public class MainPanelRow : UIListRow
        {
            // Layout constants - private.
            private const float VehicleSpriteSize = 40f;
            private const float SteamSpriteWidth = 26f;
            private const float SteamSpriteHeight = 16f;
            private const float ScrollMargin = 10f;

            // Vehicle name label.
            private UILabel _vehicleNameLabel;

            // Preview image.
            private UISprite _vehicleSprite;

            // Steam icon.
            private UISprite _steamSprite;

            /// <summary>
            /// Vehicle prefab.
            /// </summary>
            private VehicleInfo _info;

            /// <summary>
            /// Gets the height for this row.
            /// </summary>
            public override float RowHeight => VehicleRowHeight;

            /// <summary>
            /// Generates and displays a row.
            /// </summary>
            /// <param name="data">Object data to display.</param>
            /// <param name="rowIndex">Row index number (for background banding).</param>
            public override void Display(object data, int rowIndex)
            {
                _info = PrefabCollection<VehicleInfo>.GetPrefab((uint)data);
                // Perform initial setup for new rows.
                if (_vehicleNameLabel == null)
                {
                    // Add object name label.
                    _vehicleNameLabel = AddLabel(VehicleSpriteSize + Margin, width - Margin - VehicleSpriteSize - Margin - SteamSpriteWidth - ScrollMargin - Margin, wordWrap: true);

                    // Add preview sprite image.
                    _vehicleSprite = AddUIComponent<UISprite>();
                    _vehicleSprite.height = VehicleSpriteSize;
                    _vehicleSprite.width = VehicleSpriteSize;
                    _vehicleSprite.relativePosition = Vector2.zero;

                    // Add steam sprite.
                    _steamSprite = AddUIComponent<UISprite>();
                    _steamSprite.width = SteamSpriteWidth;
                    _steamSprite.height = SteamSpriteHeight;
                    _steamSprite.atlas = UITextures.InGameAtlas;
                    _steamSprite.spriteName = "SteamWorkshop";
                    _steamSprite.relativePosition = new Vector2(width - Margin - ScrollMargin - SteamSpriteWidth, (height - SteamSpriteHeight) / 2f);
                }

                _vehicleNameLabel.text = _info.GetUncheckedLocalizedTitle();

                _vehicleSprite.atlas = _info?.m_Atlas;
                _vehicleSprite.spriteName = _info?.m_Thumbnail;

                _steamSprite.isVisible = PrefabUtils.IsWorkshopAsset(_info);

                // Set initial background as deselected state.
                Deselect(rowIndex);
            }
        }
    }
}
