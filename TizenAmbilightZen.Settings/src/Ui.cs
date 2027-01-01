using System;
using Tizen.NUI;
using Tizen.NUI.BaseComponents;

namespace TizenAmbilight.Settings
{
    /// <summary>
    /// Look of the Samsung TV settings menu (One UI for TV): near-black background, a category column on
    /// the left, the selected page on the right, focus shown as a white rounded pill with dark text, the
    /// current value in grey under each title, and a short explanation at the bottom. Every size is in
    /// 1920x1080 design pixels and scaled to the real window.
    /// </summary>
    static class Theme
    {
        public static float K = 1f;
        public static float S(float v) { return v * K; }

        public static Color Hex(int rgb, float a = 1f)
        {
            return new Color(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, a);
        }

        public static readonly int Background = 0x0E0F12;
        public static readonly int Panel = 0x18191D;
        public static readonly int Popup = 0x26272C;
        public static readonly int Focus = 0xF2F2F2;
        public static readonly int Selected = 0x34363C;
        public static readonly int TextPrimary = 0xF2F2F2;
        public static readonly int TextSecondary = 0x9EA1A8;
        public static readonly int TextOnFocus = 0x111111;
        public static readonly int TextOnFocusSecondary = 0x4A4A4A;
        public static readonly int Accent = 0x2F7BF5;      // Samsung blue
        public static readonly int Track = 0x4A4C52;
        public static readonly int Positive = 0x3DD68C;
        public static readonly int Negative = 0xFF6B6B;

        public static View Box(float x, float y, float w, float h, int color, float radius = 0, float alpha = 1f)
        {
            var v = new View
            {
                Position = new Position(S(x), S(y)),
                Size = new Size(S(w), S(h)),
                BackgroundColor = Hex(color, alpha),
            };
            if (radius > 0) v.CornerRadius = S(radius);
            return v;
        }

        public static TextLabel Label(string text, float px, int color, float x, float y, float w, float h,
                                      HorizontalAlignment ha = HorizontalAlignment.Begin)
        {
            return new TextLabel(text ?? "")
            {
                Position = new Position(S(x), S(y)),
                Size = new Size(S(w), S(h)),
                PixelSize = S(px),
                TextColor = Hex(color),
                HorizontalAlignment = ha,
                VerticalAlignment = VerticalAlignment.Center,
                Ellipsis = true,
            };
        }

        public static void Move(View v, float y, int ms = 160)
        {
            var a = new Animation(ms);
            a.AnimateTo(v, "PositionY", S(y), new AlphaFunction(AlphaFunction.BuiltinFunctions.EaseOut));
            a.Play();
        }
    }

    /// <summary>One menu row: title, value underneath, and a switch for toggles.</summary>
    sealed class Row
    {
        public const float Height = 112, Width = 1160;
        public readonly SettingItem Item;
        public readonly View View;
        public float Y;          // current top within the page (rows move when advanced ones show or hide)
        readonly View _bg;
        readonly TextLabel _title, _value;
        readonly View _track, _knob;
        bool _focused;

        public Row(SettingItem item, float y)
        {
            Item = item;
            Y = y;
            View = new View { Position = new Position(0, Theme.S(y)), Size = new Size(Theme.S(Width), Theme.S(Height)) };
            _bg = Theme.Box(0, 4, Width, Height - 8, Theme.Focus, 14);
            _bg.Hide();
            View.Add(_bg);
            bool oneLine = item.Kind == ItemKind.Action;
            _title = Theme.Label(item.Title, 32, Theme.TextPrimary, 40, oneLine ? 4 : 14, Width - 200, oneLine ? Height - 8 : 46);
            View.Add(_title);
            _value = Theme.Label("", 26, Theme.TextSecondary, 40, 60, Width - (item.Kind == ItemKind.Toggle ? 200 : 80), 38);
            if (!oneLine) View.Add(_value);
            if (item.Kind == ItemKind.Toggle)
            {
                _track = Theme.Box(Width - 130, (Height - 40) / 2, 76, 40, Theme.Track, 20);
                _knob = Theme.Box(4, 4, 32, 32, 0xE6E6E6, 16);
                _track.Add(_knob);
                View.Add(_track);
            }
        }

        public void Update(SettingsModel m, bool focused)
        {
            _focused = focused;
            if (focused) _bg.Show(); else _bg.Hide();
            _title.TextColor = Theme.Hex(focused ? Theme.TextOnFocus : Theme.TextPrimary);
            _value.TextColor = Theme.Hex(focused ? Theme.TextOnFocusSecondary : Theme.TextSecondary);
            // greyed out: the reason stands beside the value and stays readable
            Block block = m.BlockOf(Item);
            string value = m.Format(Item);
            _value.Text = block == null ? value : value.Length == 0 ? block.Why : value + "   (" + block.Why + ")";
            _title.Opacity = block != null ? 0.45f : 1f;
            _value.Opacity = block != null ? 0.8f : 1f;
            if (_track != null) _track.Opacity = block != null ? 0.45f : 1f;
            if (_track != null)
            {
                bool on = m.GetToggle(Item);
                _track.BackgroundColor = Theme.Hex(on ? Theme.Accent : (focused ? 0x9A9DA5 : 0x6B6E76));
                _knob.PositionX = Theme.S(on ? 40 : 4);
                _knob.BackgroundColor = Theme.Hex(on ? 0xFFFFFF : 0xE6E6E6);
            }
        }
    }

    /// <summary>A popup over the page. Returns true from <see cref="Key"/> while it stays open.</summary>
    abstract class Popup
    {
        public const float X = 700, Y = 290, W = 1080, H = 470;
        public readonly View Root;
        protected readonly View Panel;

        /// <summary>The panel's real height: <see cref="H"/> unless a popup needs more room.</summary>
        protected readonly float PanelH;

        protected Popup(string title) : this(title, H) { }

        /// <param name="height">Panel height; a taller panel stays centred on the screen.</param>
        protected Popup(string title, float height)
        {
            PanelH = Math.Max(H, Math.Min(1000, height));
            float y = PanelH > H ? (1080 - PanelH) / 2 : Y;
            Root = Theme.Box(0, 0, 1920, 1080, 0x000000, 0, 0.55f);
            Panel = Theme.Box(X, y, W, PanelH, Theme.Popup, 20);
            Root.Add(Panel);
            Panel.Add(Theme.Label(title, 34, Theme.TextPrimary, 60, 30, W - 120, 56));
        }

        protected void Hint(string text)
        {
            Panel.Add(Theme.Label(text, 24, Theme.TextSecondary, 60, PanelH - 76, W - 120, 44, HorizontalAlignment.Center));
        }

        /// <summary>The name <see cref="Key"/> gets for a key of the remote.</summary>
        public virtual string Name(string pressed) { return KeyNames.Normalise(pressed); }
        /// <summary>Handle a key; return false to close.</summary>
        public abstract bool Key(string key);
        /// <summary>Called once when the popup closes for any reason.</summary>
        public virtual void Close() { }
    }

    /// <summary>Samsung-style slider: Left/Right step, Up/Down big step, number keys type a value.
    /// Changes apply (and are stored) while sliding, so the strip can be judged live.</summary>
    sealed class NumberPopup : Popup
    {
        readonly SettingsModel _m;
        readonly SettingItem _it;
        readonly Action _changed;
        readonly TextLabel _value;
        readonly View _fill, _knob;
        readonly Tizen.NUI.Timer _save;
        double _v;
        string _typed = "";
        const float TrackX = 80, TrackY = 270, TrackW = W - 160;

        public NumberPopup(SettingsModel m, SettingItem it, Action changed) : base(it.Title)
        {
            _m = m; _it = it; _changed = changed;
            _v = m.Clamp(it, m.GetNumber(it));
            _value = Theme.Label("", 64, Theme.TextPrimary, 60, 120, W - 120, 100, HorizontalAlignment.Center);
            Panel.Add(_value);
            Panel.Add(Theme.Box(TrackX, TrackY, TrackW, 8, Theme.Track, 4));
            _fill = Theme.Box(TrackX, TrackY, 0, 8, Theme.Accent, 4);
            Panel.Add(_fill);
            _knob = Theme.Box(TrackX - 16, TrackY - 12, 32, 32, 0xFFFFFF, 16);
            Panel.Add(_knob);
            Panel.Add(Theme.Label(Label(it.Min), 24, Theme.TextSecondary, TrackX - 40, TrackY + 30, 200, 40));
            Panel.Add(Theme.Label(Label(m.MaxOf(it)), 24, Theme.TextSecondary, TrackX + TrackW - 160, TrackY + 30, 200, 40,
                                  HorizontalAlignment.End));
            Hint("Left/Right: adjust     Up/Down: faster     0-9: type     OK: done");
            _save = new Tizen.NUI.Timer(300);
            _save.Tick += (s, e) => { Commit(); return false; };
            Render();
        }

        string Label(double v)
        {
            if (v == 0 && _it.ZeroLabel != null) return _it.ZeroLabel;
            if (v == 0 && (_it.Key == "ledCount" || _it.Key.StartsWith("leds", StringComparison.Ordinal))) return "Auto";
            return SettingsModel.FormatNumber(_it, v);
        }

        void Render()
        {
            _value.Text = _typed.Length > 0 ? _typed : Label(_v);
            double max = _m.MaxOf(_it);
            double f = max > _it.Min ? (_v - _it.Min) / (max - _it.Min) : 0;
            f = Math.Max(0, Math.Min(1, f));
            _fill.SizeWidth = Theme.S((float)(TrackW * f));
            _knob.PositionX = Theme.S((float)(TrackX - 16 + TrackW * f));
        }

        void Set(double v)
        {
            _v = _m.Clamp(_it, v);
            Render();
            _save.Stop();
            _save.Start();
        }

        void Commit()
        {
            _save.Stop();
            if (_m.Clamp(_it, _m.GetNumber(_it)) != _v) _m.SetNumber(_it, _v);
            _changed();
        }

        public override bool Key(string key)
        {
            int digit = KeyNames.Digit(key);
            if (digit >= 0 && _it.Decimals == 0)
            {
                _typed = (_typed + digit).TrimStart('0');
                if (_typed.Length > 5) _typed = _typed.Substring(_typed.Length - 5);
                double t = _typed.Length == 0 ? 0 : double.Parse(_typed);
                Set(t);
                _value.Text = _typed.Length == 0 ? "0" : _typed;
                return true;
            }
            _typed = "";
            switch (key)
            {
                case KeyNames.Left: Set(_m.Stepped(_it, _v, -_it.Step)); return true;
                case KeyNames.Right: Set(_m.Stepped(_it, _v, _it.Step)); return true;
                case KeyNames.Down: Set(_m.Stepped(_it, _v, -_it.BigStep)); return true;
                case KeyNames.Up: Set(_m.Stepped(_it, _v, _it.BigStep)); return true;
                case KeyNames.Ok:
                case KeyNames.Back: return false;
            }
            return true;
        }

        public override void Close()
        {
            Commit();
            _save.Dispose();
        }
    }

    /// <summary>IPv4 entry with the remote: four octet boxes, Up/Down change, Left/Right move,
    /// number keys type. OK stores, Back cancels. No on-screen keyboard is needed.</summary>
    sealed class IpPopup : Popup
    {
        readonly SettingsModel _m;
        readonly SettingItem _it;
        readonly Action _changed;
        readonly int[] _oct = { 192, 168, 1, 0 };
        readonly View[] _boxes = new View[4];
        readonly TextLabel[] _labels = new TextLabel[4];
        readonly TextLabel _error;
        int _pos;
        string _typed = "";
        const float BoxW = 170, BoxH = 110, Gap = 50, BoxY = 140;

        public IpPopup(SettingsModel m, SettingItem it, Action changed) : base(it.Title)
        {
            _m = m; _it = it; _changed = changed;
            string cur = m.GetString(it);
            if (UserSettings.IsIPv4(cur))
            {
                string[] p = cur.Split('.');
                for (int i = 0; i < 4; i++) _oct[i] = int.Parse(p[i]);
            }
            float x0 = (W - (4 * BoxW + 3 * Gap)) / 2;
            for (int i = 0; i < 4; i++)
            {
                float x = x0 + i * (BoxW + Gap);
                _boxes[i] = Theme.Box(x, BoxY, BoxW, BoxH, 0x3A3C42, 14);
                Panel.Add(_boxes[i]);
                _labels[i] = Theme.Label("", 52, Theme.TextPrimary, 0, 0, BoxW, BoxH, HorizontalAlignment.Center);
                _boxes[i].Add(_labels[i]);
                if (i < 3) Panel.Add(Theme.Label(".", 52, Theme.TextSecondary, x + BoxW, BoxY, Gap, BoxH, HorizontalAlignment.Center));
            }
            _error = Theme.Label("", 26, Theme.Negative, 60, BoxY + BoxH + 40, W - 120, 44, HorizontalAlignment.Center);
            Panel.Add(_error);
            Hint("Up/Down: change     Left/Right: move     0-9: type     OK: save     Back: cancel");
            Render();
        }

        void Render()
        {
            for (int i = 0; i < 4; i++)
            {
                bool f = i == _pos;
                _boxes[i].BackgroundColor = Theme.Hex(f ? Theme.Focus : 0x3A3C42);
                _labels[i].TextColor = Theme.Hex(f ? Theme.TextOnFocus : Theme.TextPrimary);
                _labels[i].Text = (f && _typed.Length > 0) ? _typed : _oct[i].ToString();
            }
        }

        void Move(int d)
        {
            _typed = "";
            _pos = Math.Max(0, Math.Min(3, _pos + d));
        }

        public override bool Key(string key)
        {
            _error.Text = "";
            int digit = KeyNames.Digit(key);
            if (digit >= 0)
            {
                string t = _typed + digit;
                if (int.Parse(t) > 255) t = digit.ToString();
                _typed = t;
                _oct[_pos] = int.Parse(t);
                // a third digit, or a value that cannot take another, completes the octet
                if (_typed.Length == 3 || _oct[_pos] * 10 > 255) { if (_pos < 3) Move(1); else _typed = ""; }
                Render();
                return true;
            }
            switch (key)
            {
                case KeyNames.Left: Move(-1); break;
                case KeyNames.Right: Move(1); break;
                case KeyNames.Up: _typed = ""; _oct[_pos] = (_oct[_pos] + 1) % 256; break;
                case KeyNames.Down: _typed = ""; _oct[_pos] = (_oct[_pos] + 255) % 256; break;
                case KeyNames.Back: return false;
                case KeyNames.Ok:
                {
                    string ip = _oct[0] + "." + _oct[1] + "." + _oct[2] + "." + _oct[3];
                    if (_oct[0] == 0 || _oct[0] == 127 || _oct[0] >= 224)
                    {
                        _error.Text = ip + " is not a device address";
                        return true;
                    }
                    if (!_m.SetString(_it, ip))
                    {
                        _error.Text = "Could not save: " + (_m.SaveError ?? "invalid address");
                        return true;
                    }
                    _changed();
                    return false;
                }
            }
            Render();
            return true;
        }
    }

    /// <summary>PIN entry with the remote: one box per digit. OK stores, Back cancels.</summary>
    sealed class PinPopup : Popup
    {
        readonly SettingsModel _m;
        readonly SettingItem _it;
        readonly Action _changed;
        readonly int[] _dig = new int[UserSettings.PinLength];
        readonly View[] _boxes = new View[UserSettings.PinLength];
        readonly TextLabel[] _labels = new TextLabel[UserSettings.PinLength];
        readonly TextLabel _error;
        int _pos;
        const float BoxW = 110, BoxH = 110, Gap = 30, BoxY = 140;

        public PinPopup(SettingsModel m, SettingItem it, Action changed) : base(it.Title)
        {
            _m = m; _it = it; _changed = changed;
            string cur = m.GetString(it);
            if (UserSettings.IsPin(cur)) for (int i = 0; i < _dig.Length; i++) _dig[i] = cur[i] - '0';
            float x0 = (W - (_dig.Length * BoxW + (_dig.Length - 1) * Gap)) / 2;
            for (int i = 0; i < _dig.Length; i++)
            {
                _boxes[i] = Theme.Box(x0 + i * (BoxW + Gap), BoxY, BoxW, BoxH, 0x3A3C42, 14);
                Panel.Add(_boxes[i]);
                _labels[i] = Theme.Label("", 52, Theme.TextPrimary, 0, 0, BoxW, BoxH, HorizontalAlignment.Center);
                _boxes[i].Add(_labels[i]);
            }
            _error = Theme.Label("", 26, Theme.Negative, 60, BoxY + BoxH + 40, W - 120, 44, HorizontalAlignment.Center);
            Panel.Add(_error);
            Hint("Up/Down: change     Left/Right: move     0-9: type     OK: save     Back: cancel");
            Render();
        }

        void Render()
        {
            for (int i = 0; i < _dig.Length; i++)
            {
                bool f = i == _pos;
                _boxes[i].BackgroundColor = Theme.Hex(f ? Theme.Focus : 0x3A3C42);
                _labels[i].TextColor = Theme.Hex(f ? Theme.TextOnFocus : Theme.TextPrimary);
                _labels[i].Text = _dig[i].ToString();
            }
        }

        public override bool Key(string key)
        {
            int digit = KeyNames.Digit(key);
            if (digit >= 0)
            {
                _dig[_pos] = digit;
                if (_pos < _dig.Length - 1) _pos++;
            }
            switch (key)
            {
                case KeyNames.Left: if (_pos > 0) _pos--; break;
                case KeyNames.Right: if (_pos < _dig.Length - 1) _pos++; break;
                case KeyNames.Up: _dig[_pos] = (_dig[_pos] + 1) % 10; break;
                case KeyNames.Down: _dig[_pos] = (_dig[_pos] + 9) % 10; break;
                case KeyNames.Back: return false;
                case KeyNames.Ok:
                    if (!_m.SetString(_it, string.Concat(_dig)))
                    {
                        _error.Text = "Could not save: " + (_m.SaveError ?? "invalid PIN");
                        return true;
                    }
                    _changed();
                    return false;
            }
            Render();
            return true;
        }
    }

    /// <summary>
    /// Free text with the TV's on-screen keyboard. The keyboard belongs to the TV: which keys still reach the app
    /// while it is open, and whether it reports opening and closing, may differ between models. So nothing is
    /// saved or closed from inside the text field: every way out of it leads to the Save button first, and
    /// from there Back always closes.
    /// </summary>
    sealed class TextPopup : Popup
    {
        const int GraceMs = 400;                // one key press may arrive twice, from the field and from the window
        readonly SettingsModel _m;
        readonly SettingItem _it;
        readonly Action _changed;
        readonly TextField _field;
        readonly View _box;
        readonly View[] _btn = new View[2];
        readonly TextLabel[] _txt = new TextLabel[2];
        readonly TextLabel _error;
        bool _open, _closed;                    // the keyboard; this popup
        int _sel = -1;                          // -1 = the text field, 0 = Save, 1 = Cancel
        DateTime _left = DateTime.MinValue;

        public TextPopup(SettingsModel m, SettingItem it, Action changed) : base(it.Title)
        {
            _m = m; _it = it; _changed = changed;
            Panel.PositionY = Theme.S(60);      // the keyboard covers the lower part of the screen
            bool set = m.GetString(it).Length > 0;
            _box = Theme.Box(60, 120, W - 120, 90, Theme.Focus, 14);
            Panel.Add(_box);
            _field = new TextField
            {
                Position = new Position(Theme.S(24), 0),
                Size = new Size(Theme.S(W - 168), Theme.S(90)),
                PixelSize = Theme.S(36),
                TextColor = Theme.Hex(Theme.TextOnFocus),
                PlaceholderTextColor = new Vector4(0.4f, 0.4f, 0.4f, 1f),
                PlaceholderText = it.Secret && set ? "Set. Leave empty to keep it" : "",
                VerticalAlignment = VerticalAlignment.Center,
                MaxLength = UserSettings.MaxText,
                Focusable = true,
                Text = it.Secret ? "" : m.GetString(it),
            };
            var im = new InputMethod
            {
                AutoCapital = InputMethod.AutoCapitalType.None,
                ActionButton = InputMethod.ActionButtonTitleType.Done,
            };
            if (it.Secret)
            {
                im.PanelLayout = InputMethod.PanelLayoutType.Password;
                var hide = new PropertyMap();
                hide.Add(HiddenInputProperty.Mode, new PropertyValue((int)HiddenInputModeType.ShowLastCharacter));
                hide.Add(HiddenInputProperty.SubstituteCharacter, new PropertyValue((int)'*'));
                hide.Add(HiddenInputProperty.ShowLastCharacterDuration, new PropertyValue(1000));
                _field.HiddenInputSettings = hide;
            }
            _field.InputMethodSettings = im.OutputMap;
            _box.Add(_field);
            _error = Theme.Label("", 26, Theme.Negative, 60, 222, W - 120, 44, HorizontalAlignment.Center);
            Panel.Add(_error);
            string[] names = { "Save", "Cancel" };
            for (int i = 0; i < 2; i++)
            {
                _btn[i] = Theme.Box(W / 2 - 330 + i * 340, 282, 320, 84, 0x3A3C42, 42);
                _txt[i] = Theme.Label(names[i], 30, Theme.TextPrimary, 0, 0, 320, 84, HorizontalAlignment.Center);
                _btn[i].Add(_txt[i]);
                Panel.Add(_btn[i]);
            }
            Hint("Keyboard: Done or Back, then Save.     It can also be typed in the Web Panel.");
            _field.KeyEvent += OnFieldKey;
            _field.GetInputMethodContext().StatusChanged += OnKeyboard;
        }

        /// <summary>Open the keyboard. Only once the popup is on the screen: a view elsewhere cannot get the focus.</summary>
        public void Edit()
        {
            _sel = -1;
            Render();
            FocusManager.Instance.FocusIndicator = new View();      // no frame of the toolkit around the field
            FocusManager.Instance.SetCurrentFocusView(_field);
            var c = _field.GetInputMethodContext();
            c.Activate();
            c.ShowInputPanel();
        }

        void Leave()
        {
            if (_closed || _sel >= 0) return;
            _sel = 0;
            _open = false;
            _left = DateTime.UtcNow;
            _field.GetInputMethodContext().HideInputPanel();
            FocusManager.Instance.ClearFocus();
            Render();
        }

        void OnKeyboard(object sender, InputMethodContext.StatusChangedEventArgs e)
        {
            bool was = _open;
            _open = e.StatusChanged;
            if (was && !_open) Leave();
        }

        bool OnFieldKey(object source, View.KeyEventArgs e)
        {
            if (e.Key.State != Tizen.NUI.Key.StateType.Down) return false;
            return InField(Name(e.Key.KeyPressedName));
        }

        const string Done = "Done", Return = "Return";

        /// <summary>The keyboard's own Done is told apart from OK on the remote, which picks a letter there. Deleting a
        /// letter is not Back.</summary>
        public override string Name(string pressed)
        {
            if (pressed == "Select") return Done;
            if (pressed == "Cancel") return KeyNames.Back;
            if (pressed == "BackSpace") return "";
            string k = KeyNames.Normalise(pressed);
            return k == KeyNames.Ok ? Return : k;
        }

        /// <summary>True when the key was for us and not a letter.</summary>
        bool InField(string key)
        {
            switch (key)
            {
                case Done:
                case KeyNames.Back: Leave(); return true;
                case Return: if (_open) return false; Edit(); return true;
            }
            return false;
        }

        void Render()
        {
            _box.BackgroundColor = Theme.Hex(_sel < 0 ? Theme.Focus : 0xB8BAC0);
            for (int i = 0; i < 2; i++)
            {
                _btn[i].BackgroundColor = Theme.Hex(i == _sel ? Theme.Focus : 0x3A3C42);
                _txt[i].TextColor = Theme.Hex(i == _sel ? Theme.TextOnFocus : Theme.TextPrimary);
            }
        }

        public override bool Key(string key)
        {
            if (_sel < 0) { InField(key); return true; }
            double ms = (DateTime.UtcNow - _left).TotalMilliseconds;
            if (ms >= 0 && ms < GraceMs) return true;
            switch (key)
            {
                case KeyNames.Up: Edit(); return true;
                case KeyNames.Left: _sel = 0; Render(); return true;
                case KeyNames.Right: _sel = 1; Render(); return true;
                case KeyNames.Back: return false;
                case Done:
                case Return:
                    if (_sel == 1) return false;
                    string s = _field.Text ?? "";
                    if (_it.Secret && s.Length == 0) return false;      // nothing typed: the stored one stays
                    if (!UserSettings.IsText(s)) { _error.Text = "No space at the start or end, please"; return true; }
                    if (!_m.SetString(_it, s)) { _error.Text = "Could not save: " + (_m.SaveError ?? "unknown error"); return true; }
                    _changed();
                    return false;
            }
            return true;
        }

        public override void Close()
        {
            _closed = true;
            try
            {
                _field.KeyEvent -= OnFieldKey;
                var c = _field.GetInputMethodContext();
                c.StatusChanged -= OnKeyboard;
                c.HideInputPanel();
                c.Deactivate();
                FocusManager.Instance.ClearFocus();
            }
            catch (Exception e) { Tizen.Log.Warn("AMBSET", "keyboard: " + e.Message); }     // the popup must still go away
        }
    }

    /// <summary>Option list, like the TV's own drop-down: Up/Down, OK selects, Back cancels.</summary>
    sealed class ChoicePopup : Popup
    {
        readonly SettingsModel _m;
        readonly SettingItem _it;
        readonly Action _changed;
        readonly View _hl;
        readonly TextLabel[] _rows;
        int _sel;
        const float RowH = 84, RowY = 110;

        // The panel grows with the list: the test pattern list has 8 entries and ran past the fixed panel.
        public ChoicePopup(SettingsModel m, SettingItem it, Action changed) : base(it.Title, RowY + it.Choices.Length * RowH + 30)
        {
            _m = m; _it = it; _changed = changed;
            _sel = Math.Max(0, Array.IndexOf(it.Choices, m.GetString(it)));
            _hl = Theme.Box(40, RowY + _sel * RowH, W - 80, RowH - 8, Theme.Focus, 14);
            Panel.Add(_hl);
            _rows = new TextLabel[it.Choices.Length];
            for (int i = 0; i < _rows.Length; i++)
            {
                _rows[i] = Theme.Label(it.ChoiceLabels[i], 30, Theme.TextPrimary, 80, RowY + i * RowH, W - 160, RowH - 8);
                Panel.Add(_rows[i]);
            }
            Render();
        }

        void Render()
        {
            Theme.Move(_hl, RowY + _sel * RowH, 120);
            for (int i = 0; i < _rows.Length; i++)
                _rows[i].TextColor = Theme.Hex(i == _sel ? Theme.TextOnFocus : Theme.TextPrimary);
        }

        public override bool Key(string key)
        {
            switch (key)
            {
                case KeyNames.Up: if (_sel > 0) { _sel--; Render(); } return true;
                case KeyNames.Down: if (_sel < _rows.Length - 1) { _sel++; Render(); } return true;
                case KeyNames.Back: return false;
                case KeyNames.Ok:
                    _m.SetString(_it, _it.Choices[_sel]);
                    _changed();
                    return false;
            }
            return true;
        }
    }

    /// <summary>Full-screen black (left) / white (right) test picture for the Measure Wait test. The
    /// service measures the middle of each half; the text stays at the top, away from those points.</summary>
    sealed class SettleTestPopup : Popup
    {
        readonly TextLabel _msg;

        public SettleTestPopup() : base("")
        {
            Panel.Hide();
            Root.BackgroundColor = Theme.Hex(0x000000);
            Root.Add(Theme.Box(960, 0, 960, 1080, 0xFFFFFF, 0));
            var band = Theme.Box(360, 40, 1200, 170, 0x3A3C42, 20);
            band.Add(Theme.Label("Measure Wait Test", 34, Theme.TextPrimary, 40, 16, 1120, 50, HorizontalAlignment.Center));
            _msg = Theme.Label("Starting...", 26, Theme.TextSecondary, 40, 70, 1120, 90, HorizontalAlignment.Center);
            _msg.MultiLine = true;
            _msg.Ellipsis = false;
            band.Add(_msg);
            Root.Add(band);
            Root.Add(Theme.Label("Back closes the test", 24, 0x777777, 1160, 1000, 700, 50, HorizontalAlignment.Center));
        }

        public void Update(string text) { _msg.Text = text ?? ""; }

        public override bool Key(string key) { return key != KeyNames.Back && key != KeyNames.Ok; }
    }

    /// <summary>The WLEDs in the network, to pick one. The service searches (it has the network privilege), this shows
    /// its list as it grows. Below it a new search and, in the setup assistant only, the address by hand: on the LED Strip
    /// page that has its own row right above.</summary>
    sealed class FindPopup : Popup
    {
        const int MaxFound = 6;
        const float RowH = 84, RowY = 190;
        static long _last;

        readonly SettingsModel _m;
        readonly SettingItem _it;
        readonly Action _picked, _search;
        readonly bool _assistant;
        readonly TextLabel _info;
        readonly View _hl;
        readonly TextLabel[] _rows = new TextLabel[MaxFound + 2];
        readonly System.Collections.Generic.List<string[]> _found = new System.Collections.Generic.List<string[]>();
        int _sel;
        bool _moved;

        /// <summary>New for each search, so an old result is never shown for a new one.</summary>
        public string Beat { get; private set; }
        /// <summary>Closed with "Enter the Address by Hand".</summary>
        public bool ByHand { get; private set; }

        public FindPopup(SettingsModel m, SettingItem it, Action picked, Action search, bool assistant) : base("Search for WLED", RowY + (MaxFound + 2) * RowH + 90)
        {
            _m = m; _it = it; _picked = picked; _search = search; _assistant = assistant;
            _info = Theme.Label("", 26, Theme.TextSecondary, 60, 96, W - 120, 84);
            _info.MultiLine = true;
            _info.Ellipsis = false;
            _info.VerticalAlignment = VerticalAlignment.Top;
            Panel.Add(_info);
            _hl = Theme.Box(40, RowY, W - 80, RowH - 8, Theme.Focus, 14);
            Panel.Add(_hl);
            for (int i = 0; i < _rows.Length; i++)
            {
                _rows[i] = Theme.Label("", 30, Theme.TextPrimary, 80, RowY + i * RowH, W - 160, RowH - 8);
                Panel.Add(_rows[i]);
            }
            Hint("Up/Down: choose     OK: use it     Back: cancel");
            NewSearch();
        }

        void NewSearch()
        {
            _last = Math.Max(_last + 1, DateTime.UtcNow.Ticks);
            Beat = UserSettings.HeartbeatFind + _last;
            _found.Clear();
            _sel = 0;
            _moved = false;
            _info.Text = "Searching your network, about 10 s...";
            Render();
        }

        public void Update(bool serviceRuns, System.Collections.Generic.Dictionary<string, object> status)
        {
            if (!serviceRuns) { _info.Text = "Waiting for the Ambilight service..."; return; }
            object o;
            string s = status.TryGetValue("wled_found", out o) ? o as string : null;
            string[] l = (s ?? "").Split('\n');
            if (l.Length < 2 || l[0] != Beat) { _info.Text = "Searching your network, about 10 s..."; return; }
            string on = _sel < _found.Count ? _found[_sel][1] : null;
            int action = _sel - _found.Count;
            _found.Clear();
            for (int i = 2; i < l.Length && _found.Count < MaxFound; i++)
            {
                string[] d = l[i].Split('\t');
                if (d.Length == 3 && UserSettings.IsIPv4(d[1])) _found.Add(d);
            }
            // the list grows under the cursor: stay on the same row, or start on the first WLED
            _sel = !_moved ? 0 : on != null ? Math.Max(0, _found.FindIndex(d => d[1] == on)) : _found.Count + action;
            bool done = l[1] == "done";
            _info.Text = !done ? "Searching your network, about 10 s..."
                       : _found.Count > 0 ? "Choose your controller. The app finds it again when its address changes."
                       : "No WLED found. Is it switched on and in the same network as the TV?" +
                         (_assistant ? "" : " You can also type its address under WLED IP Address.");
            Render();
        }

        void Render()
        {
            string used = _m.GetString(_it);
            for (int i = 0; i < _rows.Length; i++)
            {
                int a = i - _found.Count + (_assistant ? 0 : 1);        // 0 = by hand, 1 = search again
                _rows[i].Text = i < _found.Count ? _found[i][0] + "   " + _found[i][1] + (_found[i][1] == used ? "   (in use)" : "") + (_found[i][2] == "1" ? "" : "   (no answer)")
                              : a == 0 ? "Enter the Address by Hand" : a == 1 ? "Search Again" : "";
                _rows[i].TextColor = Theme.Hex(i == _sel ? Theme.TextOnFocus : Theme.TextPrimary);
            }
            _hl.PositionY = Theme.S(RowY + _sel * RowH);
        }

        public override bool Key(string key)
        {
            switch (key)
            {
                case KeyNames.Up: _moved = true; if (_sel > 0) _sel--; Render(); return true;
                case KeyNames.Down: _moved = true; if (_sel < _found.Count + (_assistant ? 1 : 0)) _sel++; Render(); return true;
                case KeyNames.Back: return false;
                case KeyNames.Ok:
                    if (_assistant && _sel == _found.Count) { ByHand = true; return false; }
                    if (_sel >= _found.Count) { NewSearch(); _search(); return true; }
                    string ip = _found[_sel][1];
                    if (ip == _m.GetString(_it)) return false;
                    if (!_m.SetString(_it, ip)) { _info.Text = "Could not save: " + (_m.SaveError ?? "invalid address"); return true; }
                    _picked();
                    return false;
            }
            return true;
        }
    }

    /// <summary>Confirmation dialog with two buttons, the destructive one first as on the TV.</summary>
    sealed class ConfirmPopup : Popup
    {
        readonly Action _confirm;
        readonly View[] _btn = new View[2];
        readonly TextLabel[] _txt = new TextLabel[2];
        int _sel = 1;   // focus starts on Cancel

        public ConfirmPopup(string title, string message, string action, Action confirm, bool focusAction = false) : base(title)
        {
            _confirm = confirm;
            if (focusAction) _sel = 0;
            var msg = Theme.Label(message, 28, Theme.TextSecondary, 60, 110, W - 120, 150);
            msg.MultiLine = true;
            msg.Ellipsis = false;
            msg.VerticalAlignment = VerticalAlignment.Top;
            Panel.Add(msg);
            string[] names = { action, "Cancel" };
            for (int i = 0; i < 2; i++)
            {
                _btn[i] = Theme.Box(W / 2 - 330 + i * 340, H - 150, 320, 84, 0x3A3C42, 42);
                _txt[i] = Theme.Label(names[i], 30, Theme.TextPrimary, 0, 0, 320, 84, HorizontalAlignment.Center);
                _btn[i].Add(_txt[i]);
                Panel.Add(_btn[i]);
            }
            Render();
        }

        void Render()
        {
            for (int i = 0; i < 2; i++)
            {
                _btn[i].BackgroundColor = Theme.Hex(i == _sel ? Theme.Focus : 0x3A3C42);
                _txt[i].TextColor = Theme.Hex(i == _sel ? Theme.TextOnFocus : Theme.TextPrimary);
            }
        }

        public override bool Key(string key)
        {
            switch (key)
            {
                case KeyNames.Left: _sel = 0; Render(); return true;
                case KeyNames.Right: _sel = 1; Render(); return true;
                case KeyNames.Back: return false;
                case KeyNames.Ok:
                    if (_sel == 0) _confirm();
                    return false;
            }
            return true;
        }
    }

    /// <summary>Remote key names, normalised. The Samsung remote sends the X11 names below; the
    /// keyboard names make the emulator and a USB keyboard work too.</summary>
    static class KeyNames
    {
        public const string Up = "Up", Down = "Down", Left = "Left", Right = "Right", Ok = "OK", Back = "Back";

        public static string Normalise(string k)
        {
            switch (k)
            {
                case "Return": case "KP_Enter": case "Select": case "Enter": return Ok;
                case "XF86Back": case "Escape": case "BackSpace": return Back;
                case "KP_Up": return Up;
                case "KP_Down": return Down;
                case "KP_Left": return Left;
                case "KP_Right": return Right;
            }
            if (k != null && k.StartsWith("KP_", StringComparison.Ordinal) && k.Length == 4 && char.IsDigit(k[3]))
                return k.Substring(3);
            return k ?? "";
        }

        public static int Digit(string k)
        {
            return (k != null && k.Length == 1 && k[0] >= '0' && k[0] <= '9') ? k[0] - '0' : -1;
        }
    }
}
