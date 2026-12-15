// <copyright file="PreviewPanel.cs" company="algernon (K. Algernon A. Sheppard)">
// Copyright (c) algernon (K. Algernon A. Sheppard). All rights reserved.
// Licensed under the MIT license. See LICENSE.txt file in the project root for full license information.
// </copyright>
using AlgernonCommons.Translation;
using ColossalFramework.UI;
using DriveIt.Utils;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace DriveIt.UI
{
    /// <summary>
    /// Panel that contains the building preview image.
    /// </summary>
    public class PreviewPanel : UIPanel
    {
        private const float ColorButtonMargin = 48f;
        private const float ColorMatchTolerance = 0.01f;

        // Colors cycled for vehicles that do not define a usable set of their own.
        private static readonly Color[] UnityDefaultColors =
        {
            Color.red,
            Color.green,
            Color.blue,
            Color.yellow,
            Color.cyan,
            Color.magenta,
            Color.white,
            Color.gray,
            Color.black,
        };

        // Panel components.
        private readonly UITextureSprite _previewSprite;
        private readonly UISprite _noPreviewSprite;
        private readonly UISprite _thumbnailSprite;
        private readonly UIButton _colorButton;
        private readonly PreviewRenderer _renderer;

        // Currently selected prefab.
        private VehicleInfo _renderInfo;

        // Currently selected color.
        private Color _color;

        // Colors the cycle button steps through for the current prefab, and the current position in them.
        private readonly List<Color> _palette = new List<Color>();
        private int _paletteIndex = -1;

        /// <summary>
        /// Raised when the user picks a color with the cycle button. The argument is the new vehicle color.
        /// </summary>
        public event Action<Color> EventColorChanged;

        /// <summary>
        /// Initializes a new instance of the <see cref="PreviewPanel"/> class.
        /// </summary>
        internal PreviewPanel()
        {
            // Size.
            width = 370f;
            height = 350f;

            // Appearance.
            opacity = 1.0f;

            _previewSprite = AddUIComponent<UITextureSprite>();
            _previewSprite.size = size;
            _previewSprite.relativePosition = Vector2.zero;

            _noPreviewSprite = AddUIComponent<UISprite>();
            _noPreviewSprite.size = size;
            _noPreviewSprite.relativePosition = Vector2.zero;

            _thumbnailSprite = AddUIComponent<UISprite>();
            _thumbnailSprite.size = size;
            _thumbnailSprite.relativePosition = Vector2.zero;

            // Color cycle button, bottom right. Added last so it sits above the preview sprites.
            _colorButton = AddUIComponent<UIButton>();
            DriveCommon.FormatButton(_colorButton);
            _colorButton.normalFgSprite = DriveCommon.TEX_PALETTE_ICON;
            _colorButton.relativePosition = new Vector2(width - ColorButtonMargin, height - ColorButtonMargin);
            _colorButton.tooltip = Translations.Translate(DriveCommon.TK_PREVIEWCOLORBTN_TOOLTIP);
            _colorButton.isEnabled = false;
            _colorButton.eventClick += (_, p) =>
            {
                p.Use();
                CycleColor();
            };

            // Keep clicks on the button from starting a camera drag on the panel underneath.
            _colorButton.eventMouseDown += (_, p) => p.Use();

            // Initialise renderer; use double size for anti-aliasing.
            _renderer = gameObject.AddComponent<PreviewRenderer>();
            _renderer.size = _previewSprite.size * 2;

            // Click-and-drag rotation.
            eventMouseDown += (component, _) => eventMouseMove += RotateCamera;

            eventMouseUp += (component, _) => eventMouseMove -= RotateCamera;

            // Zoom with mouse wheel.
            eventMouseWheel += (_, mouseEvent) =>
            {
                _renderer.zoom -= Mathf.Sign(mouseEvent.wheelDelta) * 0.25f;

                // Render updated image.
                RenderPreview();
            };
        }

        /// <summary>
        /// Sets the prefab to render. A new prefab builds a new color palette; the first entry
        /// (the default color) is selected and EventColorChanged is raised.
        /// </summary>
        /// <param name="info">Prefab to render.</param>
        public void SetTarget(VehicleInfo info)
        {
            // A new prefab has a new set of cycle colors.
            if (info != _renderInfo)
            {
                _palette.Clear();
                _paletteIndex = -1;
            }

            // Update current selection to the new prefab.
            _renderInfo = info;
            _colorButton.isEnabled = info != null;

            // Select the default color.
            SelectDefaultColor();

            // Show the updated render.
            RenderPreview();
        }

        /// <summary>
        /// Selects a specific color: the matching palette entry when there is one, otherwise the
        /// color is kept as an out-of-palette override (e.g. mirroring an in-world vehicle whose
        /// color comes from a transport line). Raises EventColorChanged.
        /// </summary>
        /// <param name="color">Color to select.</param>
        public void SetSelectedColor(Color color)
        {
            if (_renderInfo == null)
            {
                return;
            }

            if (_palette.Count == 0)
            {
                BuildPalette(_renderInfo);
            }

            color.a = 0.0f; // Make sure blinking is not set.
            _paletteIndex = -1;
            for (int i = 0; i < _palette.Count; i++)
            {
                if (SameColor(_palette[i], color))
                {
                    _paletteIndex = i;
                    break;
                }
            }

            _color = _paletteIndex >= 0 ? _palette[_paletteIndex] : color;

            RenderPreview();
            EventColorChanged?.Invoke(_color);
        }

        // Selects palette index 0 (the default color) and raises EventColorChanged.
        private void SelectDefaultColor()
        {
            if (_palette.Count == 0 && _renderInfo != null)
            {
                BuildPalette(_renderInfo);
            }

            _paletteIndex = 0;
            _color = _palette.Count > 0 ? _palette[0] : default;

            EventColorChanged?.Invoke(_color);
        }

        /// <summary>
        /// Render and show a preview of a vehicle.
        /// </summary>
        public void RenderPreview()
        {
            bool validRender = false;

            // Don't render anything without a mesh or material.
            if (_renderInfo?.m_mesh != null && _renderInfo.m_material != null)
            {
                // Render.
                _renderer.RenderVehicle(_renderInfo, _color);

                // We got a valid render; ensure preview sprite is square (decal previews can change width), set display texture, and set status flag.
                _previewSprite.relativePosition = Vector2.zero;
                _previewSprite.size = size;
                _previewSprite.texture = _renderer.texture;
                validRender = true;
            }

            // If not a valid render, try to show thumbnail instead.
            else if (_renderInfo.m_Atlas != null && !string.IsNullOrEmpty(_renderInfo.m_Thumbnail))
            {
                // Show thumbnail.
                ShowThumbnail(_renderInfo.m_Atlas, _renderInfo.m_Thumbnail);

                // All done here.
                return;
            }

            // Reset background if we didn't get a valid render.
            if (!validRender)
            {
                _previewSprite.Hide();
                _thumbnailSprite.Hide();
                _noPreviewSprite.Show();
                return;
            }

            // If we got here, we should have a render; show it.
            _noPreviewSprite.Hide();
            _thumbnailSprite.Hide();
            _previewSprite.Show();
        }

        /// <summary>
        /// Steps to the next color in the palette: the default color, the vehicle's own distinct
        /// colors and, for whitelisted AI types, the Unity default colors.
        /// </summary>
        private void CycleColor()
        {
            if (_renderInfo == null)
            {
                return;
            }

            if (_palette.Count == 0)
            {
                BuildPalette(_renderInfo);
            }

            _paletteIndex = (_paletteIndex + 1) % _palette.Count;
            _color = _palette[_paletteIndex];

            RenderPreview();
            EventColorChanged?.Invoke(_color);
        }

        private void BuildPalette(VehicleInfo info)
        {
            _palette.Clear();

            // Material color is first default
            if (info.m_material != null)
            {
                AddDistinct(info.m_material.color);
            }

            // Distinct colors the prefab defines. Vehicles without color variation repeat one color in all slots.
            AddDistinct(info.m_color0);
            AddDistinct(info.m_color1);
            AddDistinct(info.m_color2);
            AddDistinct(info.m_color3);

            // Add additional colors based on whitelisted custom color AI types.
            if (DriveCommon.SupportsCustomColor(info) && SameColor(info.m_color0, info.m_color1) && SameColor(info.m_color1, info.m_color2) && SameColor(info.m_color2, info.m_color3))
            {
                foreach (Color defaultColor in UnityDefaultColors)
                {
                    AddDistinct(defaultColor);
                }
            }
        }

        private void AddDistinct(Color color)
        {
            color.a = 0.0f; // Make sure blinking is not set.
            foreach (Color existing in _palette)
            {
                if (SameColor(existing, color))
                {
                    return;
                }
            }
            _palette.Add(color);
        }

        private static bool SameColor(Color a, Color b)
        {
            return Mathf.Abs(a.r - b.r) < ColorMatchTolerance
                && Mathf.Abs(a.g - b.g) < ColorMatchTolerance
                && Mathf.Abs(a.b - b.b) < ColorMatchTolerance;
        }

        /// <summary>
        /// Rotates the preview camera (model rotation) in accordance with mouse movement.
        /// </summary>
        /// <param name="c">Calling component.</param>
        /// <param name="p">Mouse event pareameter.</param>
        private void RotateCamera(UIComponent c, UIMouseEventParameter p)
        {
            // Change rotation.
            _renderer.cameraRotation -= p.moveDelta.x / _previewSprite.width * 360f;

            // Render updated image.
            RenderPreview();
        }

        /// <summary>
        /// Displays a prefab's UI thumbnail (instead of a render or blank panel).
        /// </summary>
        /// <param name="atlas">Thumbnail atlas.</param>
        /// <param name="thumbnail">Thumbnail sprite name.</param>
        private void ShowThumbnail(UITextureAtlas atlas, string thumbnail)
        {
            // Set thumbnail.
            _thumbnailSprite.atlas = atlas;
            _thumbnailSprite.spriteName = thumbnail;

            // Show thumbnail sprite and hide others.
            _noPreviewSprite.Hide();
            _previewSprite.Hide();
            _thumbnailSprite.Show();
        }
    }
}
