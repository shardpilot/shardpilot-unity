using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace ShardPilot
{
    public static partial class ShardPilotSdk
    {
        /// <summary>Opens a More Games shelf when the current lineup has verified local icons.</summary>
        public static bool ShowMoreGamesShelf(string store, string placement, ShardPilotPromotionOptions options)
        {
#if UNITY_2022_3_OR_NEWER
            if (options?.PresentationAllowed != true) return false;
            var runtime = Client?.Promotions();
            if (runtime == null) return false;
            var cards = runtime.Cards(store, placement, options.Capture()).Where(card => card.Card.Kind == "shelf").ToArray();
            return ShardPilotShelfOverlay.Present(runtime, cards, options);
#else
            return false;
#endif
        }
    }

    internal static class ShardPilotShelfIcon
    {
        private const ulong PngSignature = 0x89504E470D0A1A0AUL;
        private const uint PngHeaderChunk = 0x49484452;

        internal static bool MatchesDimensions(ReadOnlySpan<byte> bytes, int width, int height)
        {
            if (!ShardPilotPromotionCard.ShelfIconFits(width, height)) return false;
            if (bytes.Length >= 33 && BinaryPrimitives.ReadUInt64BigEndian(bytes) == PngSignature)
                return BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(8)) == 13 &&
                    BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(12)) == PngHeaderChunk &&
                    BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(16)) == (uint)width &&
                    BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(20)) == (uint)height;

            return MatchesJpegDimensions(bytes, width, height);
        }

        private static bool MatchesJpegDimensions(ReadOnlySpan<byte> bytes, int width, int height)
        {
            if (bytes.Length < 4 || bytes[0] != 0xff || bytes[1] != 0xd8) return false;
            var frameFound = false;
            for (var offset = 2; offset < bytes.Length;)
            {
                if (bytes[offset++] != 0xff) return false;
                while (offset < bytes.Length && bytes[offset] == 0xff) offset++;
                if (offset == bytes.Length) return false;
                var marker = bytes[offset++];
                if (marker <= 0x01 || (marker >= 0xd0 && marker <= 0xd9) || bytes.Length - offset < 2) return false;

                var length = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(offset));
                if (length < 2 || length > bytes.Length - offset) return false;
                if (marker == 0xda) return frameFound && length >= 6;
                if (marker >= 0xc0 && marker <= 0xcf && marker != 0xc4 && marker != 0xc8 && marker != 0xcc)
                {
                    // Accept sequential and progressive JPEG frames. The dimensions precede the component table.
                    if (marker > 0xc2 || frameFound || length < 8 || bytes[offset + 7] == 0 ||
                        length != 8 + 3 * bytes[offset + 7] ||
                        BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(offset + 3)) != height ||
                        BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(offset + 5)) != width) return false;
                    frameFound = true;
                }
                offset += length;
            }
            return false;
        }
    }

    internal sealed class ShardPilotShelfState
    {
        private readonly int _count;
        private readonly Func<int, ShardPilotPromotionAction, bool> _record;
        private readonly HashSet<int> _displayed = new HashSet<int>();
        private bool _closed;

        internal ShardPilotShelfState(int count, Func<int, ShardPilotPromotionAction, bool> record)
        {
            (_count, _record) = (count, record);
        }

        internal bool Visible(int index)
        {
            if (_closed || index < 0 || index >= _count) return false;
            if (_displayed.Contains(index)) return true;
            return _record(index, ShardPilotPromotionAction.Shown) && _displayed.Add(index);
        }

        internal bool Click(int index) => !_closed && _displayed.Contains(index) && _record(index, ShardPilotPromotionAction.Clicked);

        internal void Dismiss()
        {
            if (_closed) return;
            _closed = true;
            foreach (var index in _displayed.OrderBy(value => value)) _record(index, ShardPilotPromotionAction.Closed);
            _displayed.Clear();
        }
    }

#if UNITY_2022_3_OR_NEWER
    internal sealed class ShardPilotShelfOverlay : MonoBehaviour
    {
        private static ShardPilotShelfOverlay _active;
        private ShardPilotPromotionsRuntime _runtime;
        private ShardPilotPromotion[] _cards;
        private ShardPilotPromotionOptions _options;
        private ShardPilotPromotionContext _openedWith;
        private ShardPilotShelfState _state;
        private Texture2D[] _icons;
        private bool[] _invalid;
        private Vector2 _scroll;
        private GUIStyle _wrappedLabel, _playLabel;

        internal static bool Present(ShardPilotPromotionsRuntime runtime, ShardPilotPromotion[] cards, ShardPilotPromotionOptions options)
        {
            if (_active != null || cards.Length == 0 || !runtime.Current()) return false;
            var overlay = new GameObject("ShardPilot More Games Shelf").AddComponent<ShardPilotShelfOverlay>();
            overlay._runtime = runtime;
            overlay._cards = cards;
            overlay._options = options;
            overlay._openedWith = options.Capture();
            overlay._icons = new Texture2D[cards.Length];
            overlay._invalid = new bool[cards.Length];
            overlay._state = new ShardPilotShelfState(cards.Length, (index, action) => runtime.Current() &&
                (action == ShardPilotPromotionAction.Clicked ? runtime.OpenStore(cards[index], options) : runtime.Record(cards[index], options, action)));
            _active = overlay;
            return true;
        }

        private void OnGUI()
        {
            if (_options.Child && !_openedWith.Child && _runtime.Current())
                _runtime.Selection.SetPromotionsCountersConsent(false, child: true);
            if (!_runtime.Current() || !_options.PresentationAllowed || _options.Age != _openedWith.Age ||
                _options.Child != _openedWith.Child || _options.Language != _openedWith.Language ||
                !_runtime.Selection.IsCurrentLineup(_cards[0].Card, _options.Offline))
            {
                Dismiss();
                return;
            }
            var input = Event.current;
            if (input.type == EventType.KeyDown && input.keyCode == KeyCode.Escape)
            {
                input.Use();
                Dismiss();
                return;
            }
            var width = Mathf.Min(544, Screen.width - 24);
            var height = Mathf.Min(624, Screen.height - 24);
            if (width < 210 || height < 144) return;
            var frame = new Rect((Screen.width - width) / 2f, (Screen.height - height) / 2f, width, height);
            GUI.Box(frame, "More Games");
            var area = new Rect(frame.x + 12, frame.y + 30, width - 24, height - 80);
            const float rowHeight = 94;
            var content = new Rect(0, 0, area.width - 20, Mathf.Max(area.height, rowHeight * _cards.Length));
            _scroll = GUI.BeginScrollView(area, _scroll, content);
            try
            {
                var now = DateTimeOffset.Now;
                for (var index = 0; index < _cards.Length; index++)
                {
                    var top = rowHeight * index;
                    if (top + rowHeight <= _scroll.y || top >= _scroll.y + area.height || !_cards[index].Card.IsInWindow(now))
                    {
                        if (_icons[index] != null) Destroy(_icons[index]);
                        _icons[index] = null;
                        continue;
                    }
                    var iconInView = top + 75 > _scroll.y && top + 11 < _scroll.y + area.height;
                    DrawRow(index, top, content.width, input.type == EventType.Repaint, iconInView);
                }
            }
            finally { GUI.EndScrollView(); }
            if (GUI.Button(new Rect(frame.xMax - 94, frame.yMax - 40, 80, 28), "Close")) Dismiss();
        }

        private void DrawRow(int index, float top, float width, bool repaint, bool iconInView)
        {
            if (_invalid[index]) return;
            var promotion = _cards[index];
            if (repaint && _icons[index] == null)
            {
                _icons[index] = ReadIcon(promotion.Card);
                if (_icons[index] == null) _invalid[index] = true;
            }
            if (_icons[index] == null || (repaint && iconInView && !_state.Visible(index))) return;
            GUI.Box(new Rect(0, top, width, 86), GUIContent.none);
            GUI.DrawTexture(new Rect(8, top + 11, 64, 64), _icons[index], ScaleMode.ScaleToFit);
            if (_wrappedLabel == null) _wrappedLabel = new GUIStyle(GUI.skin.label) { wordWrap = true };
            GUI.Label(new Rect(80, top + 9, width - 164, 24), promotion.Title);
            GUI.Label(new Rect(80, top + 35, width - 164, 49), promotion.Line, _wrappedLabel);
            var play = _runtime.HasDemo(promotion, _options);
            if (play)
            {
                var primary = new Rect(width - 70, top + 9, 62, 30);
                GUI.DrawTexture(primary, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0, new Color(0.08f, 0.38f, 0.8f), 0, 4);
                if (_playLabel == null)
                {
                    _playLabel = new GUIStyle(GUIStyle.none) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };
                    _playLabel.normal.textColor = Color.white;
                }
                if (GUI.Button(primary, "Play", _playLabel) ||
                    GUI.Button(new Rect(0, top, width - 76, 86), GUIContent.none, GUIStyle.none))
                    _runtime.OpenDemo(promotion, _options);
            }
            if (GUI.Button(new Rect(width - 70, top + (play ? 47 : 27), 62, 30), "Open")) _state.Click(index);
        }

        private static Texture2D ReadIcon(ShardPilotPromotionCard card)
        {
            if (!ShardPilotPromotionCard.ShelfIconFits(card.ImageWidth, card.ImageHeight)) return null;
            var digest = Path.GetFileName(card.LocalPath);
            if (!ShardPilotPromotionsLineupWire.IsDigest(digest) || card.ImageBytes <= 0 || card.ImageBytes > 2097152) return null;
            Texture2D texture = null;
            try
            {
                var bytes = ShardPilotPromotionsCache.ReadFile(card.LocalPath, card.ImageBytes);
                if (bytes.Length != card.ImageBytes || ShardPilotPromotionsLineupWire.Hash(bytes) != digest ||
                    !ShardPilotShelfIcon.MatchesDimensions(bytes, card.ImageWidth, card.ImageHeight)) return null;
                texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (ImageConversion.LoadImage(texture, bytes, markNonReadable: true) &&
                    texture.width == card.ImageWidth && texture.height == card.ImageHeight) return texture;
            }
            catch (Exception error) when (error is UnityException || ShardPilotPromotionsCache.IsStorageError(error)) { }
            if (texture != null) Destroy(texture);
            return null;
        }

        private void Dismiss()
        {
            _state.Dismiss();
            Destroy(gameObject);
        }

        private void OnDestroy()
        {
            _state?.Dismiss();
            if (_icons != null) foreach (var icon in _icons) if (icon != null) Destroy(icon);
            if (ReferenceEquals(_active, this)) _active = null;
        }
    }
#endif
}
