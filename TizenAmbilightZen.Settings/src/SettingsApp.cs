using System;
using System.Collections.Generic;
using System.IO;
using Tizen.Applications;
using Tizen.NUI;
using Tizen.NUI.BaseComponents;
using Path = System.IO.Path;

namespace TizenAmbilight.Settings
{
    /// <summary>
    /// The on-TV settings screen. It only edits <c>settings.json</c> in the package's data directory (saved
    /// on every change); the Ambilight service, which shares that directory, notices the file within a
    /// second and applies it live. While open it also writes a heartbeat so the service reports its status
    /// and, on the LED Layout page, shows the edge colour test.
    /// </summary>
    sealed class SettingsApp : NUIApplication
    {
        const string ServiceAppId = "dev.ninjaduck90.TizenAmbilightZen";
        /// <summary>The original TizenAmbilight service, whose settings can be imported once.</summary>
        const string LegacyServiceAppId = "dev.ritwickverma.TizenAmbilight";
        const float PageX = 680, ListY = 230, ListH = 616, HelpY = 876;
        const float CatY = 240, CatH = 72;         // ten pages above the status line

        sealed class Page
        {
            public View Root, Content;
            public readonly List<Row> Rows = new List<Row>();
            public float Scroll;
        }

        SettingsModel _model;
        string _dataDir;
        bool _defaultsSeen;
        Window _win;
        readonly List<Page> _pages = new List<Page>();
        readonly List<TextLabel> _catLabels = new List<TextLabel>();
        readonly List<int> _itemIndex = new List<int>();
        View _catHl, _statusDot;
        TextLabel _pageTitle, _pageDesc, _help, _statusText;
        Popup _popup;
        Tizen.NUI.Timer _timer;
        int _cat;
        bool _inItems;

        static void Main(string[] args)
        {
            new SettingsApp().Run(args);
        }

        protected override void OnCreate()
        {
            base.OnCreate();
            _dataDir = LinkDir();
            _model = new SettingsModel(_dataDir, Path.Combine(_dataDir, UserSettings.DefaultsFileName));
            _model.LegacySettingsPath = Path.Combine(LinkDir(LegacyServiceAppId), UserSettings.FileName);
            _defaultsSeen = File.Exists(Path.Combine(_dataDir, UserSettings.DefaultsFileName));
            _win = Window.Instance;
            Theme.K = _win.WindowSize.Width / 1920f;
            _win.BackgroundColor = Theme.Hex(Theme.Background);
            Build();
            _win.KeyEvent += OnKey;
            _timer = new Tizen.NUI.Timer(2000);
            _timer.Tick += (s, e) => { Tick(); return true; };
            LaunchService();
            Tick();
            _timer.Start();
            FirstRun();
        }

        // ================================================================ setup assistant

        /// <summary>Steps of the setup assistant: each opens the editor of one setting on its page.</summary>
        static readonly string[] WizardSteps =
        {
            "wledIp", "ledCount", "ledsTop", "ledsRight", "ledsBottom", "ledsLeft", "mapOffset", "mapReverse",
            "ppiPreset", WizardDone,
        };
        const string WizardDone = "_wizardDone";
        readonly Queue<string> _wizard = new Queue<string>();

        /// <summary>First start: offer the original app's settings, and run the setup assistant while no WLED
        /// address is set, so a fresh install never sits there sending to nowhere.</summary>
        void FirstRun()
        {
            try
            {
                if (!_model.HasUserValues && _model.HasLegacySettings)
                {
                    if (_model.NeedsSetup) QueueWizard();   // runs after this popup unless the import sets it all
                    Open(new ConfirmPopup("Welcome to TizenAmbilightZen",
                        "Settings of the original TizenAmbilight were found on this TV. Take them over now? " +
                        "Afterwards you can uninstall the original app.", "Import",
                        () =>
                        {
                            _model.ImportLegacy();
                            if (!_model.NeedsSetup) _wizard.Clear();
                            Changed();
                        }, true));
                    return;
                }
                if (_model.NeedsSetup)
                {
                    GoTo("wledIp");
                    Open(new ConfirmPopup("Welcome to TizenAmbilightZen",
                        "No LED strip is set up yet. The setup assistant looks for your WLED controller, then asks for " +
                        "the LEDs per side, where the strip starts and its direction. Every step can be changed later.",
                        "Start", QueueWizard, true));
                }
            }
            catch (Exception e) { Tizen.Log.Warn("AMBSET", "first run: " + e.Message); }
        }

        void QueueWizard()
        {
            _wizard.Clear();
            foreach (string k in WizardSteps) _wizard.Enqueue(k);
        }

        /// <summary>Open the next step once no popup is showing (called whenever a popup closes).</summary>
        void NextWizardStep()
        {
            while (_wizard.Count > 0 && _popup == null)
            {
                string k = _wizard.Dequeue();
                if (k == WizardDone)
                {
                    var test = _model.Find(SettingsModel.TestKey);
                    if (test != null)
                    {
                        GoTo(SettingsModel.TestKey);
                        _model.SetToggle(test, true);
                        Changed();
                    }
                    Open(new ConfirmPopup("Setup complete",
                        "The Edge Colour Test is on: the top of the TV should glow red, the right green, the bottom blue " +
                        "and the left yellow. If not, change Start Position or Direction on this page.", "OK", () => { }, true));
                    return;
                }
                var it = _model.Find(k);
                if (it == null) continue;
                GoTo(k);
                switch (it.Kind)
                {
                    case ItemKind.Ip: OpenSearch(true); break;
                    case ItemKind.Number: Open(new NumberPopup(_model, it, Changed)); break;
                    case ItemKind.Choice: Open(new ChoicePopup(_model, it, Changed)); break;
                }
            }
        }

        /// <summary>Show the page holding that setting with the setting focused.</summary>
        void GoTo(string key)
        {
            for (int c = 0; c < _model.Categories.Count; c++)
            {
                int i = _model.Categories[c].Items.FindIndex(it => it.Key == key);
                if (i < 0) continue;
                ShowCategory(c);
                _inItems = true;
                FocusItem(i);
                return;
            }
        }

        protected override void OnPause()
        {
            base.OnPause();
            _timer?.Stop();
            StopHeartbeat();
        }

        protected override void OnResume()
        {
            base.OnResume();
            if (_model == null) return;
            _model.Reload();
            Tick();
            _timer?.Start();
        }

        protected override void OnTerminate()
        {
            _wizard.Clear();
            _timer?.Stop();
            CloseTopPopup();
            StopHeartbeat();
            base.OnTerminate();
        }

        // ================================================================ layout

        void Build()
        {
            var root = _win.GetDefaultLayer();

            var left = Theme.Box(0, 0, 600, 1080, Theme.Panel);
            root.Add(left);
            left.Add(Theme.Label("TizenAmbilightZen", 42, Theme.TextPrimary, 80, 86, 500, 70));
            left.Add(Theme.Label("Settings", 28, Theme.TextSecondary, 80, 152, 480, 44));
            _catHl = Theme.Box(40, CatY, 520, CatH - 8, Theme.Focus, 14);
            left.Add(_catHl);
            for (int i = 0; i < _model.Categories.Count; i++)
            {
                var l = Theme.Label(_model.Categories[i].Title, 32, Theme.TextPrimary, 80, CatY + i * CatH, 440, CatH - 8);
                _catLabels.Add(l);
                left.Add(l);
            }
            _statusDot = Theme.Box(80, 994, 16, 16, Theme.TextSecondary, 8);
            left.Add(_statusDot);
            _statusText = Theme.Label("", 24, Theme.TextSecondary, 110, 980, 460, 44);
            left.Add(_statusText);

            _pageTitle = Theme.Label("", 44, Theme.TextPrimary, PageX + 40, 80, 1160, 64);
            root.Add(_pageTitle);
            _pageDesc = Theme.Label("", 26, Theme.TextSecondary, PageX + 40, 146, 1160, 76);
            _pageDesc.MultiLine = true;
            _pageDesc.Ellipsis = false;
            _pageDesc.VerticalAlignment = VerticalAlignment.Top;
            root.Add(_pageDesc);

            foreach (var c in _model.Categories)
            {
                var p = new Page
                {
                    Root = new View
                    {
                        Position = new Position(Theme.S(PageX), Theme.S(ListY)),
                        Size = new Size(Theme.S(Row.Width), Theme.S(ListH)),
                        ClippingMode = ClippingModeType.ClipChildren,
                    },
                    Content = new View(),
                };
                p.Root.Add(p.Content);
                for (int i = 0; i < c.Items.Count; i++)
                {
                    var r = new Row(c.Items[i], i * Row.Height);
                    p.Rows.Add(r);
                    p.Content.Add(r.View);
                }
                p.Root.Hide();
                root.Add(p.Root);
                _pages.Add(p);
                _itemIndex.Add(0);
            }

            root.Add(Theme.Box(PageX + 40, HelpY - 24, Row.Width - 40, 2, Theme.Track));
            _help = Theme.Label("", 26, Theme.TextSecondary, PageX + 40, HelpY, Row.Width - 40, 1072 - HelpY);
            _help.MultiLine = true;
            _help.Ellipsis = false;
            _help.VerticalAlignment = VerticalAlignment.Top;
            root.Add(_help);

            ShowCategory(0);
        }

        void ShowCategory(int i)
        {
            _pages[_cat].Root.Hide();
            _cat = i;
            _pages[_cat].Root.Show();
            _pageTitle.Text = _model.Categories[_cat].Title;
            _pageDesc.Text = _model.Categories[_cat].Description;
            Theme.Move(_catHl, CatY + _cat * CatH);
            Refresh();
        }

        /// <summary>Repaint everything that depends on the values: other rows can change with one edit
        /// (edge counts change the layout summary, Auto Brightness dims Gamma, ...).</summary>
        void Refresh()
        {
            _catHl.BackgroundColor = Theme.Hex(_inItems ? Theme.Selected : Theme.Focus);
            for (int i = 0; i < _catLabels.Count; i++)
                _catLabels[i].TextColor = Theme.Hex(i == _cat && !_inItems ? Theme.TextOnFocus : Theme.TextPrimary);
            var page = _pages[_cat];
            LayoutRows(page);
            for (int i = 0; i < page.Rows.Count; i++)
                page.Rows[i].Update(_model, _inItems && i == _itemIndex[_cat]);
            if (_model.SaveError != null)
            {
                _help.TextColor = Theme.Hex(Theme.Negative);
                _help.Text = "Could not save the setting: " + _model.SaveError;
            }
            else
            {
                _help.TextColor = Theme.Hex(Theme.TextSecondary);
                SettingItem it = _inItems ? page.Rows[_itemIndex[_cat]].Item : null;
                Block block = it != null ? _model.BlockOf(it) : null;
                _help.Text = it == null ? _model.Categories[_cat].Description : (block != null ? block + "\n" : "") + it.Help;
            }
            bool fresh = _model.StatusFresh;
            _statusDot.BackgroundColor = Theme.Hex(fresh ? Theme.Positive : Theme.Negative);
            if (!fresh && (DateTime.UtcNow - _model.OpenedUtc).TotalSeconds < 10) _statusDot.BackgroundColor = Theme.Hex(Theme.TextSecondary);
            _statusText.Text = fresh ? "Service running" : "Service not connected";
            if (fresh && SmoothTestRunning())
            {
                _statusDot.BackgroundColor = Theme.Hex(Theme.Accent);
                _statusText.Text = "Test pattern running";
            }
        }

        /// <summary>Stack the visible rows; advanced rows are hidden until "Show Advanced Settings" is on.</summary>
        void LayoutRows(Page page)
        {
            float y = 0;
            foreach (var r in page.Rows)
            {
                if (_model.IsVisible(r.Item)) { r.View.Show(); r.View.PositionY = Theme.S(y); r.Y = y; y += Row.Height; }
                else r.View.Hide();
            }
        }

        /// <summary>Next visible row from i in direction dir (+1/-1); stays put at the ends.</summary>
        int NextVisible(int i, int dir)
        {
            var rows = _pages[_cat].Rows;
            for (int j = i + dir; j >= 0 && j < rows.Count; j += dir)
                if (_model.IsVisible(rows[j].Item)) return j;
            return i;
        }

        void FocusItem(int i)
        {
            var page = _pages[_cat];
            i = Math.Max(0, Math.Min(page.Rows.Count - 1, i));
            if (!_model.IsVisible(page.Rows[i].Item)) i = NextVisible(i, -1);
            _itemIndex[_cat] = i;
            LayoutRows(page);
            float top = page.Rows[i].Y, bottom = top + Row.Height;
            if (top < page.Scroll) page.Scroll = top;
            else if (bottom > page.Scroll + ListH) page.Scroll = bottom - ListH;
            Theme.Move(page.Content, -page.Scroll);
            Refresh();
        }

        // ================================================================ keys

        void OnKey(object sender, Window.KeyEventArgs e)
        {
            if (e.Key.State != Key.StateType.Down) return;
            string k = _popup != null ? _popup.Name(e.Key.KeyPressedName) : KeyNames.Normalise(e.Key.KeyPressedName);
            if (_popup != null)
            {
                if (!_popup.Key(k)) CloseTopPopup();
                return;
            }
            if (!_inItems)
            {
                switch (k)
                {
                    case KeyNames.Up: if (_cat > 0) ShowCategory(_cat - 1); break;
                    case KeyNames.Down: if (_cat < _pages.Count - 1) ShowCategory(_cat + 1); break;
                    case KeyNames.Right:
                    case KeyNames.Ok: _inItems = true; FocusItem(_itemIndex[_cat]); break;
                    case KeyNames.Back: Exit(); break;
                }
                return;
            }
            switch (k)
            {
                case KeyNames.Up: FocusItem(NextVisible(_itemIndex[_cat], -1)); break;
                case KeyNames.Down: FocusItem(NextVisible(_itemIndex[_cat], 1)); break;
                case KeyNames.Left:
                case KeyNames.Back: _inItems = false; Refresh(); break;
                case KeyNames.Ok: Activate(_pages[_cat].Rows[_itemIndex[_cat]].Item); break;
                case KeyNames.Right:
                {
                    var it = _pages[_cat].Rows[_itemIndex[_cat]].Item;
                    if (it.Kind == ItemKind.Number) Activate(it);
                    break;
                }
            }
        }

        void Activate(SettingItem it)
        {
            switch (it.Kind)
            {
                case ItemKind.Toggle:
                    _model.SetToggle(it, !_model.GetToggle(it));
                    Changed();
                    break;
                case ItemKind.Number: Open(new NumberPopup(_model, it, Changed)); break;
                // only a new WLED address needs a restart
                case ItemKind.Ip: Open(new IpPopup(_model, it, () => { Changed(); if (it.Key == "wledIp") RestartService(); })); break;
                case ItemKind.Text:
                    OpenText(it);
                    break;
                case ItemKind.Pin: Open(new PinPopup(_model, it, Changed)); break;
                case ItemKind.Choice: Open(new ChoicePopup(_model, it, Changed)); break;
                case ItemKind.Action:
                    if (it.Key.StartsWith("_profile:", StringComparison.Ordinal))
                    {
                        string id = it.Key.Substring("_profile:".Length);
                        Open(new ConfirmPopup("Load profile: " + it.Title,
                            it.Help + " The values apply straight away.", "Load",
                            () => { _model.LoadProfile(id); Changed(); }));
                        break;
                    }
                    if (it.Key == "_import")
                    {
                        if (_model.HasLegacySettings)
                            Open(new ConfirmPopup("Import from TizenAmbilight",
                                "Every setting of the original TizenAmbilight app replaces the current one here. " +
                                "The LED strip updates straight away.", "Import",
                                () => { _model.ImportLegacy(); Changed(); }));
                        else
                            Open(new ConfirmPopup("Import from TizenAmbilight",
                                "No settings of the original app were found. It must still be installed and signed " +
                                "with the same certificate as TizenAmbilightZen.", "OK", () => { }));
                        break;
                    }
                    if (it.Key == "_settleRetest")
                    {
                        Open(new SettleTestPopup());
                        Heartbeat();
                        break;
                    }
                    if (it.Key == "_wledFind")
                    {
                        OpenSearch(false);
                        break;
                    }
                    if (it.Key == "_apiNewToken")
                    {
                        if (_model.GetToggle(_model.Find(SettingsModel.LocalApiKey)))
                            Open(new ConfirmPopup("New Token",
                                "The old token stops working at once. Home Assistant needs the new one.", "Make new",
                                () => { _model.RenewApiToken(); Changed(); }));
                        break;
                    }
                    if (it.Key == "_restart")
                    {
                        RestartService();
                        Refresh();
                        break;
                    }
                    if (it.Key == "_reset")
                        Open(new ConfirmPopup("Reset Settings",
                            "Every setting changed here goes back to the value installed with the app, " +
                            "and the Web Panel, the API and MQTT are turned off. The LED strip updates straight away.", "Reset", () => { _model.Reset(); Changed(); }));
                    break;
            }
        }

        void Changed()
        {
            Refresh();
            Heartbeat();
        }

        /// <summary>The on-screen keyboard is the TV's; where it does not work, say how else to do it.</summary>
        void OpenText(SettingItem it)
        {
            try
            {
                var p = new TextPopup(_model, it, Changed);
                Open(p);
                p.Edit();
            }
            catch (Exception e)
            {
                Tizen.Log.Warn("AMBSET", "keyboard: " + e.GetType().Name + ": " + e.Message);
                try { if (_popup is TextPopup) CloseTopPopup(); } catch { _popup = null; }
                Open(new ConfirmPopup(it.Title, "The TV's keyboard cannot be opened here. Turn on the Web Panel instead, open its address in a " +
                    "browser and go to the page MQTT there.", "OK", () => { }, true));
            }
        }

        /// <summary>The list of WLEDs found. In the setup assistant the address can be typed from there too.</summary>
        void OpenSearch(bool assistant)
        {
            Open(new FindPopup(_model, _model.Find("wledIp"), () => { Changed(); RestartService(); }, Heartbeat, assistant));
            Heartbeat();
        }

        void Open(Popup p)
        {
            _popup = p;
            _win.GetDefaultLayer().Add(p.Root);
        }

        void CloseTopPopup()
        {
            if (_popup == null) return;
            var p = _popup;
            _popup = null;
            p.Close();
            p.Root.Unparent();
            p.Root.Dispose();
            Refresh();
            var fp = p as FindPopup;
            if (fp != null && fp.ByHand)
            {
                Open(new IpPopup(_model, _model.Find("wledIp"), () => { Changed(); RestartService(); }));
                return;                         // the assistant goes on after that one
            }
            NextWizardStep();
        }

        // ================================================================ service link

        void Tick()
        {
            Heartbeat();
            RelaunchIfDue();
            _model.Sync();                  // changed in the web panel meanwhile
            // the service publishes defaults.json when it starts; pick it up if it was not there yet
            if (!_defaultsSeen && File.Exists(Path.Combine(_dataDir, UserSettings.DefaultsFileName)))
            {
                _defaultsSeen = true;
                _model.Reload();
            }
            string status = Path.Combine(_dataDir, UserSettings.StatusFileName);
            _model.StatusFresh = UserSettings.IsFresh(status, DateTime.UtcNow, UserSettings.HeartbeatFreshMs);
            if (_model.StatusFresh) _model.Status = UserSettings.Read(status);
            var stp = _popup as SettleTestPopup;
            if (stp != null) stp.Update(_model.StatusFresh ? _model.SettleText() : "Waiting for the Ambilight service...");
            var fp = _popup as FindPopup;
            if (fp != null) fp.Update(_model.StatusFresh, _model.Status);
            _model.ServiceError = _model.StatusFresh ? null : ReadServiceError();
            Refresh();
        }

        /// <summary>The exception line of service-error.txt (its third line), or null.</summary>
        string ReadServiceError()
        {
            try
            {
                string p = Path.Combine(_dataDir, UserSettings.ErrorFileName);
                if (!File.Exists(p)) return null;
                string[] lines = File.ReadAllLines(p);
                string msg = lines.Length > 2 ? lines[2] : lines.Length > 0 ? lines[lines.Length - 1] : "";
                string stage = lines.Length > 1 ? lines[1].Replace("stage: ", "") : "";
                return (msg.Length > 140 ? msg.Substring(0, 140) + "..." : msg) +
                       (stage.Length > 0 ? " (during " + stage + ")" : "");
            }
            catch { return null; }
        }

        /// <summary>"test" only while the LED Layout page is open with the colour test on, so leaving
        /// the page (or the app) always gives the strip back to the picture.</summary>
        void Heartbeat()
        {
            var test = _model.Find(SettingsModel.TestKey);
            bool onLayout = test != null && _model.Categories[_cat].Items.Contains(test);
            string beat = onLayout && _model.GetToggle(test) ? UserSettings.HeartbeatTest : UserSettings.HeartbeatOpen;
            // The smoothing / white balance test stays on on EVERY page until it is set back to "Off"
            // (or the app closes), so values can be changed on other pages while it runs.
            if (SmoothTestRunning())
                beat = UserSettings.HeartbeatSmooth + _model.GetString(_model.Find(SettingsModel.SmoothTestKey));
            if (_popup is SettleTestPopup) beat = UserSettings.HeartbeatSettle;   // the test picture is showing
            var fp = _popup as FindPopup;
            if (fp != null) beat = fp.Beat;
            try
            {
                UserSettings.WriteText(Path.Combine(_dataDir, UserSettings.HeartbeatFileName), beat);
            }
            catch (Exception e)
            {
                Tizen.Log.Warn("AMBSET", "heartbeat: " + e.Message);
            }
        }

        bool SmoothTestRunning()
        {
            var smooth = _model.Find(SettingsModel.SmoothTestKey);
            return smooth != null && _model.GetString(smooth) != "0";
        }

        void StopHeartbeat()
        {
            try { File.Delete(Path.Combine(_dataDir, UserSettings.HeartbeatFileName)); }
            catch { }
        }

        /// <summary>The service starts on boot; start it here too, so a fresh install or a crash does not
        /// leave the settings with nothing to apply them.</summary>
        // ================================================================ service restart
        // The app cannot kill the service (that needs a platform privilege), so it asks: it writes
        // restart-request, the service exits within about a second, and the app launches it again.
        // Two launches, 3 s and 7 s later: launching a service that still runs does nothing, so the
        // second one covers a slow exit.
        DateTime _relaunch1 = DateTime.MaxValue, _relaunch2 = DateTime.MaxValue;

        void RestartService()
        {
            try
            {
                UserSettings.WriteText(Path.Combine(_dataDir, UserSettings.RestartFileName),
                                       DateTime.UtcNow.ToString("o"));
            }
            catch (Exception e)
            {
                Tizen.Log.Warn("AMBSET", "restart request: " + e.Message);
                return;
            }
            _model.RestartingUntilUtc = DateTime.UtcNow.AddSeconds(10);
            _relaunch1 = DateTime.UtcNow.AddSeconds(3);
            _relaunch2 = DateTime.UtcNow.AddSeconds(7);
        }

        void RelaunchIfDue()
        {
            DateTime now = DateTime.UtcNow;
            if (now >= _relaunch1) { _relaunch1 = DateTime.MaxValue; LaunchService(); }
            if (now >= _relaunch2) { _relaunch2 = DateTime.MaxValue; LaunchService(); }
        }

        static void LaunchService()
        {
            try
            {
                var ac = new AppControl { ApplicationId = ServiceAppId, Operation = AppControlOperations.Default };
                AppControl.SendLaunchRequest(ac);
            }
            catch (Exception e)
            {
                Tizen.Log.Warn("AMBSET", "launch service: " + e.Message);
            }
        }

        /// <summary>The service package's shared/trusted directory, where it reads settings.json. This
        /// app is a separate package (see UserSettings); both are signed with the same author
        /// certificate, which is what lets this app write there.</summary>
        static string LinkDir() { return LinkDir(ServiceAppId); }

        static string LinkDir(string serviceAppId)
        {
            try
            {
                string d = ApplicationManager.GetInstalledApplication(serviceAppId)?.SharedTrustedPath;
                if (!string.IsNullOrEmpty(d)) return d;
            }
            catch (Exception e) { Tizen.Log.Warn("AMBSET", "service app info: " + e.Message); }
            // same layout as our own: apps_rw/<pkgid>/shared/trusted
            try
            {
                string own = Application.Current.DirectoryInfo.SharedTrusted;
                string pkgDir = Path.GetDirectoryName(Path.GetDirectoryName(own.TrimEnd('/')));
                return Path.Combine(Path.GetDirectoryName(pkgDir), serviceAppId, "shared", "trusted");
            }
            catch { }
            return Path.Combine("/opt/usr/home/owner/apps_rw", serviceAppId, "shared", "trusted");
        }
    }
}
