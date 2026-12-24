using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using D2D = SharpDX.Direct2D1;
using D2DRaw = SharpDX.Mathematics.Interop;
using D2DX = SharpDX.DXGI;

namespace MusicBeePlugin
{
    // Tiny diagnostic log (max 60 lines, repeated lines skipped) beside the plugin settings file.
    internal static class PluginLog
    {
        public static string FilePath;
        public static bool Enabled = true;
        private static int written;
        private static string lastMessage;

        public static void Info(string message)
        {
            Append(message);
        }

        public static void Write(string where, Exception ex)
        {
            Append(where + ": " + ex.GetType().Name + ": " + ex.Message);
        }

        private static void Append(string message)
        {
            try
            {
                if (!Enabled || string.IsNullOrEmpty(FilePath) || written >= 60 || message == lastMessage) return;
                lastMessage = message;
                written++;
                File.AppendAllText(FilePath, DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + " " + message + Environment.NewLine);
            }
            catch
            {
            }
        }

    }

    // Radial spectrum response and segmented-bar settings.
    internal sealed class LookSettings
    {
        public float Sensitivity = 1f;      // 0.1 .. 10
        public float Smoothing = 0.35f;     // 0 .. 0.95
        public int RefreshRate = 30;        // 15 / 30 / 60 FPS
        public bool Segmented;              // bars made of stacked pieces
        public int Segments = 8;            // pieces per bar (2..40)
        public int SegmentGap = 3;          // px between the pieces (0..10)

        public void Clamp()
        {
            if (RefreshRate != 15 && RefreshRate != 30 && RefreshRate != 60) RefreshRate = 30;
            if (float.IsNaN(Sensitivity) || Sensitivity < 0.1f || Sensitivity > 10f) Sensitivity = 1f;
            if (float.IsNaN(Smoothing) || Smoothing < 0f || Smoothing > 0.95f) Smoothing = 0.35f;
            Segments = Math.Max(2, Math.Min(40, Segments));
            SegmentGap = Math.Max(0, Math.Min(10, SegmentGap));
        }

        public void Load(string name, string value)
        {
            switch (name)
            {
                case "Sensitivity": float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out Sensitivity); break;
                case "Smoothing": float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out Smoothing); break;
                case "RefreshRate": int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out RefreshRate); break;
                case "Segmented": bool.TryParse(value, out Segmented); break;
                case "Segments": int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out Segments); break;
                case "SegmentGap": int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out SegmentGap); break;
            }
        }

        public IEnumerable<string> Lines(string prefix)
        {
            yield return prefix + ".Sensitivity=" + Sensitivity.ToString(CultureInfo.InvariantCulture);
            yield return prefix + ".Smoothing=" + Smoothing.ToString(CultureInfo.InvariantCulture);
            yield return prefix + ".RefreshRate=" + RefreshRate.ToString(CultureInfo.InvariantCulture);
            yield return prefix + ".Segmented=" + Segmented;
            yield return prefix + ".Segments=" + Segments.ToString(CultureInfo.InvariantCulture);
            yield return prefix + ".SegmentGap=" + SegmentGap.ToString(CultureInfo.InvariantCulture);
        }
    }

    internal sealed class SpectrumSettings
    {
        public int BarSpacing = 2;
        public LookSettings RadialLook = new LookSettings { Segmented = true };

        public float Sensitivity { get { return RadialLook.Sensitivity; } set { RadialLook.Sensitivity = value; } }
        public float Smoothing { get { return RadialLook.Smoothing; } set { RadialLook.Smoothing = value; } }
        public int RefreshRate { get { return RadialLook.RefreshRate; } set { RadialLook.RefreshRate = value; } }

        public void ResetRadialLook()
        {
            RadialLook = new LookSettings { Segmented = true };
        }
        public bool CenteredFrequencyRange;
        public Color CustomTopColor = Color.FromArgb(100, 240, 220);
        public Color CustomBottomColor = Color.FromArgb(20, 110, 220);
        public int RadialInnerSize = 246;
        public int RadialBarCount = 72;
        public int BarOpacity = 100;
        public int BarLength = 100;
        public bool RadialLinkChannels = true;
        public bool RadialSpin;
        public int RadialSpinSpeed = 30;
        public bool RadialSpinClockwise = true;

        // Floating (borderless, transparent) window shown outside the MusicBee window
        public bool FloatingEnabled;
        public int FloatingOpacity = 100;        // whole floating window (bars + background), 20..100
        public bool ClickThroughBackground = true;   // transparent background lets clicks through; only the spectrum area is clickable
        public bool GpuAcceleration;
        public bool LoggingEnabled = true;
        public bool FadeSpectrumOnPlayPause = true;
        public int FloatingLayer;                // 0 = always on top, 1 = only on the desktop (behind other windows), 2 = on top only while MusicBee is the active program
        public int FloatingX = int.MinValue;
        public int FloatingY = int.MinValue;
        public const int FloatingMinSize = 80;
        public const int FloatingDefaultSize = 720;
        public const int FloatingMaxSize = FloatingDefaultSize * 3;   // mouse wheel / edges: at most 3x the default
        public int FloatingWidth = FloatingDefaultSize;
        public int FloatingHeight = FloatingDefaultSize;
        public bool RotatingCdEnabled = true;
        public float CdSpinSpeed = 120f;
        public int CdSpinUpMs = 1200;
        public int CdOpacity = 100;
        public int CdHubAlpha = 37;
        public int CdShineAlpha = 18;
        public bool CdSpinEnabled = true;
        public int CdKnobStyle;
        public int CdKnobSize = 14;
        public int CdRimAlpha = 59;
        public bool CdBlurEnabled;
        public int CdBlurIntensity = 50;
        public bool CdCoverWhenStopped;

        public float GetRadialInnerRadius(float outerRadius)
        {
            return Math.Min(outerRadius * 0.9f, Math.Max(5f, RadialInnerSize / 2f));
        }
    }

    public partial class Plugin
    {
        private Plugin.MusicBeeApiInterface mbApi;
        private readonly SpectrumSettings settings = new SpectrumSettings();
        private System.Windows.Forms.Timer refreshTimer;
        private string settingsFilePath;
        private static string pluginDataDirectory;
        private static ResolveEventHandler dependencyResolver;
        private SpectrumFloatingWindow floatingWindow;
        private SpectrumRenderer levelReader;
        private bool ticking;
        private string currentArtworkBase64;
        private bool isPlaying;
        private int trackSequence;
        private System.Threading.Timer artworkRetryTimer;

        static Plugin()
        {
            ConfigureDependencyResolver();
        }

        public PluginInfo GetInfo()
        {
            return new PluginInfo
            {
                PluginInfoVersion = PluginInfoVersion,
                Type = PluginType.General,
                Name = "RotatingElement",
                Description = "Radial spectrum visualizer with a centered rotating album-art CD in a transparent floating window.",
                Author = "You",
                TargetApplication = string.Empty,
                VersionMajor = 1,
                VersionMinor = 0,
                Revision = 0,
                MinInterfaceVersion = MinInterfaceVersion,
                MinApiRevision = MinApiRevision,
                ReceiveNotifications = ReceiveNotificationFlags.PlayerEvents,
                ConfigurationPanelHeight = 0
            };
        }

        public PluginInfo Initialise(IntPtr apiInterfacePtr)
        {
            mbApi = new Plugin.MusicBeeApiInterface();
            mbApi.Initialise(apiInterfacePtr);
            ConfigureDependencyResolver();
            LoadSettings();
            PluginLog.Enabled = settings.LoggingEnabled;

            // Tools menu entry to show or hide the floating window.
            try
            {
                if (mbApi.MB_AddMenuItem != null)
                {
                    // one command: "RotatingElement ON" while the window is off, "RotatingElement OFF" while it is shown
                    object added = mbApi.MB_AddMenuItem("mnuTools/" + ToolsOnText, CommandText,
                        (s, e) => ToggleFloatingWindow());
                    toolsMenuItem = added as ToolStripItem;
                    UpdateToolsMenuText(false);
                }
            }
            catch
            {
            }

            return GetInfo();
        }

        private static void ConfigureDependencyResolver()
        {
            var assemblyLocation = typeof(Plugin).Assembly.Location;
            var pluginDirectory = string.IsNullOrEmpty(assemblyLocation)
                ? null
                : Path.GetDirectoryName(assemblyLocation);
            if (string.IsNullOrEmpty(pluginDirectory)) return;

            pluginDataDirectory = Path.Combine(pluginDirectory, "RotatingElement");
            if (dependencyResolver == null) dependencyResolver = ResolvePluginDependency;
            if (dependencyResolver != null)
                AppDomain.CurrentDomain.AssemblyResolve -= dependencyResolver;
            AppDomain.CurrentDomain.AssemblyResolve += dependencyResolver;
        }

        private static Assembly ResolvePluginDependency(object sender, ResolveEventArgs args)
        {
            var name = new AssemblyName(args.Name).Name;
            if (name != "SharpDX" && name != "SharpDX.Direct2D1" && name != "SharpDX.DXGI")
                return null;

            var path = Path.Combine(pluginDataDirectory ?? string.Empty, name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        }

        // ----------------------------------------------------------------------------------
        // All settings live in ONE window (see SettingsWindow below). The right-click menu only opens it.
        // ----------------------------------------------------------------------------------
        private SettingsWindow settingsWindow;

        private const string CommandText = "RotatingElement: switch on / off";   // name of the command in MusicBee (toolbar list)
        private const string ToolsOnText = "RotatingElement ON";
        private const string ToolsOffText = "RotatingElement OFF";
        private ToolStripItem toolsMenuItem;

        private Image toolsIconOn;
        private Image toolsIconOff;

        // Icon presets of the Tools command: "ON" icon (colored spectrum ring) and "OFF" icon (gray ring with a red slash).
        // Own icons can be used instead: put RotatingElement-icon-on.png / RotatingElement-icon-off.png (16x16) into the
        // folder that holds RotatingElementPlugin-settings.ini.
        private Image GetToolsIcon(bool on)
        {
            if (on && toolsIconOn != null) return toolsIconOn;
            if (!on && toolsIconOff != null) return toolsIconOff;

            Image icon = null;
            try
            {
                if (!string.IsNullOrEmpty(settingsFilePath))
                {
                    var file = Path.Combine(Path.GetDirectoryName(settingsFilePath) ?? string.Empty,
                        on ? "RotatingElement-icon-on.png" : "RotatingElement-icon-off.png");
                    if (File.Exists(file))
                    {
                        using (var stream = File.OpenRead(file))
                        using (var loaded = Image.FromStream(stream))
                        {
                            icon = new Bitmap(loaded);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                PluginLog.Write("tools icon file", ex);
                icon = null;
            }

            if (icon == null) icon = DrawToolsIcon(on);
            if (on) toolsIconOn = icon;
            else toolsIconOff = icon;
            return icon;
        }

        private static Image DrawToolsIcon(bool on, int size = 16)
        {
            var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bitmap))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                g.ScaleTransform(size / 16f, size / 16f);   // drawn on a 16x16 grid, scaled to any size
                var color = on ? Color.FromArgb(0, 190, 140) : Color.FromArgb(140, 140, 140);
                var lengths = new[] { 5.0f, 3.2f, 5.0f, 2.4f, 4.2f, 5.0f, 2.8f, 4.6f, 3.0f, 5.0f, 2.6f, 4.0f };
                using (var pen = new Pen(color, 1.4f))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    for (var i = 0; i < lengths.Length; i++)
                    {
                        var angle = 2.0 * Math.PI * i / lengths.Length;
                        var startRadius = 2.6f;
                        var endRadius = startRadius + lengths[i];
                        g.DrawLine(pen, 8f + (float)Math.Sin(angle) * startRadius, 8f - (float)Math.Cos(angle) * startRadius,
                            8f + (float)Math.Sin(angle) * endRadius, 8f - (float)Math.Cos(angle) * endRadius);
                    }
                }

                if (!on)
                {
                    using (var slash = new Pen(Color.FromArgb(215, 50, 50), 2f))
                    {
                        slash.StartCap = LineCap.Round;
                        slash.EndCap = LineCap.Round;
                        g.DrawLine(slash, 2.5f, 13.5f, 13.5f, 2.5f);
                    }
                }
            }

            return bitmap;
        }

        private void UpdateToolsMenuText(bool windowShown)
        {
            try
            {
                if (toolsMenuItem == null || toolsMenuItem.IsDisposed) toolsMenuItem = FindToolsMenuItem();
                if (toolsMenuItem != null)
                {
                    // the command shows what a click will do: "ON" (window is off) / "OFF" (window is shown), each with its own icon
                    toolsMenuItem.Text = windowShown ? ToolsOffText : ToolsOnText;
                    toolsMenuItem.Image = GetToolsIcon(!windowShown);
                }
            }
            catch (Exception ex)
            {
                PluginLog.Write("tools menu text", ex);
            }
        }

        private static ToolStripItem FindToolsMenuItem()
        {
            foreach (Form form in Application.OpenForms)
            {
                foreach (Control control in form.Controls)
                {
                    var found = FindMenuItemIn(control);
                    if (found != null) return found;
                }
            }

            return null;
        }

        private static ToolStripItem FindMenuItemIn(Control control)
        {
            var strip = control as ToolStrip;
            if (strip != null)
            {
                var item = FindMenuItemIn(strip.Items);
                if (item != null) return item;
            }

            foreach (Control child in control.Controls)
            {
                var found = FindMenuItemIn(child);
                if (found != null) return found;
            }

            return null;
        }

        private static ToolStripItem FindMenuItemIn(ToolStripItemCollection items)
        {
            foreach (ToolStripItem item in items)
            {
                var text = (item.Text ?? string.Empty).Replace("&", string.Empty);
                if (text == ToolsOnText || text == ToolsOffText) return item;
                var menuItem = item as ToolStripDropDownItem;
                if (menuItem != null && menuItem.HasDropDownItems)
                {
                    var found = FindMenuItemIn(menuItem.DropDownItems);
                    if (found != null) return found;
                }
            }

            return null;
        }

        private void ShowSettingsWindow()
        {
            try
            {
                if (settingsWindow != null && !settingsWindow.IsDisposed)
                {
                    settingsWindow.BringToFront();
                    settingsWindow.Activate();
                    return;
                }

                var window = new SettingsWindow(this);
                settingsWindow = window;
                window.FormClosed += (_, __) =>
                {
                    if (ReferenceEquals(settingsWindow, window)) settingsWindow = null;
                };
                window.Show();
            }
            catch (Exception ex)
            {
                PluginLog.Write("ShowSettingsWindow", ex);
                settingsWindow = null;
            }
        }

        // Size slider: sets the width, the height follows with the current aspect ratio of the active mode.
        private void SetFloatingSize(int width)
        {
            width = Math.Max(SpectrumSettings.FloatingMinSize, Math.Min(SpectrumSettings.FloatingMaxSize, width));
            if (floatingWindow != null && !floatingWindow.IsDisposed)
            {
                floatingWindow.SetWidthKeepAspect(width);
                return;
            }

            var oldWidth = settings.FloatingWidth;
            var oldHeight = settings.FloatingHeight;
            var height = (int)Math.Round(oldHeight * (double)width / Math.Max(1, oldWidth));
            height = Math.Max(SpectrumSettings.FloatingMinSize, Math.Min(SpectrumSettings.FloatingMaxSize, height));
            settings.FloatingWidth = width;
            settings.FloatingHeight = height;
            SaveSettings();
        }

        // The one settings window. Looks like a plain Windows settings dialog: bold section headers,
        // "Name: value" sliders, radio buttons, check boxes, buttons along the bottom. Every change is
        // applied immediately; the settings file is written shortly after the last change.
        private sealed class SettingsWindow : Form
        {
            private readonly float scale;      // display scaling (1.0 = 96 dpi); every pixel value goes through S()
            private readonly int ControlsWidth;
            private readonly int Pad;

            private readonly Plugin owner;
            private readonly SpectrumSettings s;
            private readonly Panel body;
            private readonly Panel canvas;                       // holds the section cards, laid out in 1..3 columns
            private readonly List<Panel> cards = new List<Panel>();
            private readonly Dictionary<Panel, int> preferredColumns = new Dictionary<Panel, int>();
            private Panel current;                               // the section card being built
            private int currentPreferredColumn = -1;
            private bool arranging;
            private readonly System.Windows.Forms.Timer saveTimer;
            private readonly List<Action> refreshers = new List<Action>();
            private readonly Font normalFont = new Font("Segoe UI", 9f);
            private readonly Font headerFont = new Font("Segoe UI", 9f, FontStyle.Bold);
            private bool loading;
            private int y = 6;

            public SettingsWindow(Plugin owner)
            {
                this.owner = owner;
                s = owner.settings;

                // Own DPI scaling instead of WinForms AutoScale: all controls are placed by hand, so every
                // size is multiplied by the display scale here and nothing is scaled a second time later.
                using (var g = Graphics.FromHwnd(IntPtr.Zero)) scale = Math.Max(1f, g.DpiX / 96f);
                ControlsWidth = S(330);
                Pad = S(16);

                SuspendLayout();
                AutoScaleMode = AutoScaleMode.None;
                Font = normalFont;
                Text = "RotatingElement - settings";
                FormBorderStyle = FormBorderStyle.Sizable;
                MaximizeBox = true;
                MinimizeBox = false;
                ShowInTaskbar = false;
                StartPosition = FormStartPosition.CenterScreen;
                TopMost = true;   // the floating window is topmost too: stay above it

                saveTimer = new System.Windows.Forms.Timer { Interval = 400 };
                saveTimer.Tick += (_, __) =>
                {
                    saveTimer.Stop();
                    owner.SaveSettings();
                };

                body = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
                var bottom = new Panel { Dock = DockStyle.Bottom, Height = S(46) };
                canvas = new Panel { Left = 0, Top = 0 };
                body.Controls.Add(canvas);
                body.Resize += (_, __) => ArrangeCards();
                Controls.Add(body);     // fill first, then the bottom strip
                Controls.Add(bottom);

                BuildContent();
                FinishSection();

                var resetButton = new Button { Text = "Reset all settings", Left = Pad, Top = S(10), Width = S(125), Height = S(25), UseVisualStyleBackColor = true };
                resetButton.Click += (_, __) =>
                {
                    owner.ResetSettings();
                    RefreshAll();
                };
                var saveButton = new Button { Text = "Save settings", Left = Pad + S(133), Top = S(10), Width = S(110), Height = S(25), UseVisualStyleBackColor = true };
                saveButton.Click += (_, __) =>
                {
                    saveTimer.Stop();
                    owner.SaveSettings();
                    saveButton.Text = "Saved";
                    var flash = new System.Windows.Forms.Timer { Interval = 1500 };
                    flash.Tick += (a, b) =>
                    {
                        flash.Stop();
                        flash.Dispose();
                        if (!IsDisposed) saveButton.Text = "Save settings";
                    };
                    flash.Start();
                };
                var closeButton = new Button { Text = "Close", Left = Pad + S(251), Top = S(10), Width = S(75), Height = S(25), UseVisualStyleBackColor = true };
                closeButton.Click += (_, __) => Close();
                bottom.Controls.Add(resetButton);
                bottom.Controls.Add(saveButton);
                bottom.Controls.Add(closeButton);
                CancelButton = closeButton;

                var maxHeight = Screen.PrimaryScreen.WorkingArea.Height - S(120);
                var cardWidth = ControlsWidth + 2 * Pad;
                var totalCardHeight = 0;
                foreach (var card in cards) totalCardHeight += card.Height;
                var startWidth = Math.Min(3 * cardWidth + SystemInformation.VerticalScrollBarWidth + S(4),
                    Screen.PrimaryScreen.WorkingArea.Width - S(32));
                ClientSize = new Size(startWidth, Math.Max(S(420), Math.Min(totalCardHeight / 2 + S(160) + bottom.Height, maxHeight)));
                MinimumSize = SizeFromClientSize(new Size(Math.Max(cardWidth + SystemInformation.VerticalScrollBarWidth + S(4), 2 * Pad + S(484)), S(300)));

                Activated += (_, __) => RefreshAll();
                RefreshAll();
                ResumeLayout(false);
                ArrangeCards();
            }

            // ------------------------------------------------------------------ content
            private void BuildContent()
            {
                Header("Radial spectrum");
                RadialOptions();
                StackedOptions();

                Header("Sound response", 0);
                Slider("Sensitivity", 1, 100, () => (int)Math.Round(s.Sensitivity * 10), value => s.Sensitivity = value / 10f,
                    value => "x" + (value / 10f).ToString("0.0", CultureInfo.InvariantCulture));
                Slider("Smoothing", 0, 95, () => (int)Math.Round(s.Smoothing * 100), value => s.Smoothing = value / 100f, value => value + " %");
                Check("Fade spectrum and CD on play/pause (uses CD spin time)",
                    () => s.FadeSpectrumOnPlayPause, value => s.FadeSpectrumOnPlayPause = value);
                var refreshRates = new[] { 15, 30, 60 };
                Slider("Refresh rate", 0, 2, () => s.RefreshRate == 15 ? 0 : (s.RefreshRate == 60 ? 2 : 1), value => s.RefreshRate = refreshRates[value],
                    value => refreshRates[value] + " FPS");

                Header("Rotating CD", 2);
                RotatingCdOptions();

                Header("Bars");
                Slider("Bar length", 10, 100, () => s.BarLength, value => s.BarLength = value, value => value + " %");
                Slider("Bar opacity", 10, 100, () => s.BarOpacity, value => s.BarOpacity = value, value => value + " %");
                Slider("Bar spacing", 0, 20, () => s.BarSpacing, value => s.BarSpacing = value, value => value + " px");
                Check("Centered frequency range", () => s.CenteredFrequencyRange, value => s.CenteredFrequencyRange = value);
                ButtonRow(
                    Btn("Top bar color...", () => owner.ChooseBarColor(true)),
                    Btn("Bottom bar color...", () => owner.ChooseBarColor(false)));

                Header("Floating window");
                Check("Use Direct2D GPU acceleration for bars and rotating CD", () => s.GpuAcceleration, value => s.GpuAcceleration = value);
                Check("Enable diagnostic log file", () => s.LoggingEnabled, value => s.LoggingEnabled = value);
                Check("Show floating window", () => owner.floatingWindow != null && !owner.floatingWindow.IsDisposed, value =>
                {
                    var shown = owner.floatingWindow != null && !owner.floatingWindow.IsDisposed;
                    if (value != shown) owner.ToggleFloatingWindow();
                });
                Slider("Size (the mouse wheel over it works too)", SpectrumSettings.FloatingMinSize, SpectrumSettings.FloatingMaxSize,
                    () => owner.floatingWindow != null && !owner.floatingWindow.IsDisposed ? owner.floatingWindow.Width : s.FloatingWidth,
                    value => owner.SetFloatingSize(value), value => value + " px");
                Slider("Opacity of the whole window", 20, 100, () => s.FloatingOpacity, value => s.FloatingOpacity = value, value => value + " %");
                Check("Empty background lets clicks through (only the spectrum area is clickable)", () => s.ClickThroughBackground, value => s.ClickThroughBackground = value);
                Radios(new[] { "Always on top", "Only on desktop (behind other windows)", "On top only in the MusicBee window" },
                    () => s.FloatingLayer, index => s.FloatingLayer = index);
                ButtonRow(Btn("Reset position and size", owner.ResetFloatingPlacement));
            }

            private void RotatingCdOptions()
            {
                Check("Show album-art CD", () => s.RotatingCdEnabled, value => s.RotatingCdEnabled = value);
                Check("Spin while music is playing", () => s.CdSpinEnabled, value => s.CdSpinEnabled = value);
                Slider("Spin speed", 10, 720, () => (int)Math.Round(s.CdSpinSpeed), value => s.CdSpinSpeed = value, value => value + " deg/s");
                Slider("Spin-up / spin-down time", 0, 5000, () => s.CdSpinUpMs, value => s.CdSpinUpMs = value, value => value + " ms");
                Slider("CD opacity", 10, 100, () => s.CdOpacity, value => s.CdOpacity = value, value => value + " %");
                Slider("Inner circle opacity", 0, 100, () => s.CdHubAlpha, value => s.CdHubAlpha = value, value => value + " %");
                Slider("Shine / reflections", 0, 100, () => s.CdShineAlpha, value => s.CdShineAlpha = value, value => value + " %");
                Slider("Edge rim", 0, 100, () => s.CdRimAlpha, value => s.CdRimAlpha = value, value => value + " %");
                Radios(new[] { "No center knob", "Silver center knob", "Gold center knob" },
                    () => s.CdKnobStyle, index => s.CdKnobStyle = index);
                Slider("Knob size", 5, 40, () => s.CdKnobSize, value => s.CdKnobSize = value, value => value + " %");
                Check("Radial blur while spinning", () => s.CdBlurEnabled, value => s.CdBlurEnabled = value);
                Slider("Blur intensity", 0, 100, () => s.CdBlurIntensity, value => s.CdBlurIntensity = value, value => value + " %");
                Check("When stopped: turn upright and show a plain cover", () => s.CdCoverWhenStopped, value => s.CdCoverWhenStopped = value);
            }

            // Stacked pieces are specific to the radial spectrum.
            private void StackedOptions()
            {
                Check("Bars made of stacked pieces", () => s.RadialLook.Segmented, value => s.RadialLook.Segmented = value);
                Slider("Pieces per bar", 2, 40, () => s.RadialLook.Segments, value => s.RadialLook.Segments = value, value => value.ToString(CultureInfo.InvariantCulture));
                Slider("Gap between pieces", 0, 10, () => s.RadialLook.SegmentGap, value => s.RadialLook.SegmentGap = value, value => value + " px");
            }

            private void RadialOptions()
            {
                Slider("Bars around the radial spectrum", 8, 240, () => s.RadialBarCount, value => s.RadialBarCount = value, value => value.ToString(CultureInfo.InvariantCulture));
                Slider("Center hole size", 10, 2000, () => s.RadialInnerSize, value => s.RadialInnerSize = value, value => value + " px");
                Check("Spin the radial spectrum", () => s.RadialSpin, value => s.RadialSpin = value);
                Slider("Spin speed", 1, 360, () => Math.Min(360, s.RadialSpinSpeed), value => s.RadialSpinSpeed = value, value => value + " deg/s");
                Radios(new[] { "Clockwise", "Counter-clockwise" },
                    () => s.RadialSpinClockwise ? 0 : 1, index => s.RadialSpinClockwise = index == 0);
                Check("Link left and right signal", () => s.RadialLinkChannels, value => s.RadialLinkChannels = value);
            }

            private int S(int pixels)
            {
                return (int)Math.Round(pixels * scale);
            }

            // ------------------------------------------------------------------ building blocks
            private void Header(string text, int preferredColumn = -1)
            {
                FinishSection();
                currentPreferredColumn = preferredColumn;
                current = new Panel { Width = ControlsWidth + 2 * Pad, Height = S(100) };
                current.Paint += (sender, e) =>
                {
                    // black line around the whole group
                    var card = (Panel)sender;
                    using (var pen = new Pen(Color.Black, 1f))
                    {
                        e.Graphics.DrawRectangle(pen, S(4), S(4), card.Width - S(9), card.Height - S(9));
                    }
                };
                y = S(12);
                current.Controls.Add(new Label { Text = text, Font = headerFont, AutoSize = true, Left = Pad, Top = y });
                y += S(26);
            }

            private void FinishSection()
            {
                if (current == null) return;
                current.Height = y + S(12);
                cards.Add(current);
                if (currentPreferredColumn >= 0) preferredColumns[current] = currentPreferredColumn;
                canvas.Controls.Add(current);
                current = null;
                currentPreferredColumn = -1;
            }

            // Puts the section cards into as many columns (1 to 3) as fit into the window width.
            private void ArrangeCards()
            {
                if (arranging || cards.Count == 0) return;
                arranging = true;
                try
                {
                    var cardWidth = cards[0].Width;
                    var available = body.Width - SystemInformation.VerticalScrollBarWidth;
                    var columns = Math.Max(1, Math.Min(3, available / Math.Max(1, cardWidth)));
                    var heights = new int[columns];
                    canvas.SuspendLayout();
                    foreach (var card in cards)
                    {
                        card.Visible = true;
                        int column;
                        if (!preferredColumns.TryGetValue(card, out column))
                        {
                            column = 0;
                            for (var i = 1; i < columns; i++)
                            {
                                if (heights[i] < heights[column]) column = i;
                            }
                        }
                        else if (column >= columns)
                        {
                            column = columns - 1;
                        }

                        card.Location = new Point(column * cardWidth, heights[column]);
                        heights[column] += card.Height;
                    }

                    var tallest = 0;
                    foreach (var h in heights) tallest = Math.Max(tallest, h);
                    canvas.Size = new Size(columns * cardWidth, tallest + S(8));
                    canvas.ResumeLayout(false);
                }
                finally
                {
                    arranging = false;
                }
            }

            private CheckBox Check(string text, Func<bool> get, Action<bool> set)
            {
                var box = new CheckBox
                {
                    Text = text,
                    AutoSize = true,
                    MaximumSize = new Size(ControlsWidth, 0),
                    Left = Pad,
                    Top = y
                };
                box.CheckedChanged += (_, __) =>
                {
                    if (!loading) Change(() => set(box.Checked));
                };
                current.Controls.Add(box);
                refreshers.Add(() => box.Checked = get());
                y += S(26);
                return box;
            }

            private TrackBar Slider(string title, int min, int max, Func<int> get, Action<int> set, Func<int, string> format)
            {
                var label = new Label { AutoSize = true, Left = Pad, Top = y };
                var bar = new TrackBar
                {
                    AutoSize = false,
                    Minimum = min,
                    Maximum = max,
                    TickStyle = TickStyle.None,
                    SmallChange = 1,
                    LargeChange = Math.Max(1, (max - min) / 10),
                    Left = Pad - S(8),
                    Top = y + S(18),
                    Width = ControlsWidth + S(16),
                    Height = S(30)
                };
                Action<int> show = value => label.Text = title + ": " + format(value);
                bar.ValueChanged += (_, __) =>
                {
                    show(bar.Value);
                    if (!loading) Change(() => set(bar.Value));
                };
                bar.MouseWheel += OnSliderWheel;   // the wheel scrolls the window instead of moving the slider
                current.Controls.Add(label);
                current.Controls.Add(bar);
                refreshers.Add(() =>
                {
                    var value = Math.Max(min, Math.Min(max, get()));
                    bar.Value = value;
                    show(value);
                });
                y += S(54);
                return bar;
            }

            private void Radios(string[] options, Func<int> get, Action<int> set)
            {
                // each group sits in its own container, otherwise all radio buttons of the window would exclude each other
                var host = new Panel { Left = Pad, Top = y, Width = ControlsWidth, Height = options.Length * S(26) };
                var radios = new List<RadioButton>();
                for (var i = 0; i < options.Length; i++)
                {
                    var index = i;
                    var radio = new RadioButton { Text = options[i], AutoSize = true, Left = 0, Top = i * S(26) };
                    radio.CheckedChanged += (_, __) =>
                    {
                        if (!loading && radio.Checked) Change(() => set(index));
                    };
                    host.Controls.Add(radio);
                    radios.Add(radio);
                }

                current.Controls.Add(host);
                refreshers.Add(() =>
                {
                    var current = get();
                    for (var i = 0; i < radios.Count; i++) radios[i].Checked = i == current;
                });
                y += host.Height + S(4);
            }

            private static KeyValuePair<string, Action> Btn(string text, Action click)
            {
                return new KeyValuePair<string, Action>(text, click);
            }

            private void ButtonRow(params KeyValuePair<string, Action>[] buttons)
            {
                var x = Pad;
                foreach (var entry in buttons)
                {
                    var click = entry.Value;
                    var button = new Button
                    {
                        Text = entry.Key,
                        Left = x,
                        Top = y,
                        Height = S(25),
                        Width = TextRenderer.MeasureText(entry.Key, normalFont).Width + S(24),
                        UseVisualStyleBackColor = true
                    };
                    button.Click += (_, __) =>
                    {
                        try
                        {
                            click();
                        }
                        catch (Exception ex)
                        {
                            PluginLog.Write("settings button", ex);
                        }
                        RefreshAll();
                    };
                    current.Controls.Add(button);
                    x += button.Width + S(8);
                }

                y += S(32);
            }

            // ------------------------------------------------------------------ behavior
            private void Change(Action update)
            {
                try
                {
                    update();
                    owner.ApplySettings();
                    saveTimer.Stop();
                    saveTimer.Start();   // write the file once, shortly after the last change
                    ArrangeCards();
                }
                catch (Exception ex)
                {
                    PluginLog.Write("settings change", ex);
                }
            }

            private void RefreshAll()
            {
                loading = true;
                try
                {
                    foreach (var refresh in refreshers) refresh();
                }
                finally
                {
                    loading = false;
                }

                ArrangeCards();
            }

            private void OnSliderWheel(object sender, MouseEventArgs e)
            {
                var handled = e as HandledMouseEventArgs;
                if (handled != null) handled.Handled = true;
                var offset = -body.AutoScrollPosition.Y;
                body.AutoScrollPosition = new Point(0, Math.Max(0, offset - e.Delta));
            }

            protected override void OnFormClosed(FormClosedEventArgs e)
            {
                if (saveTimer.Enabled)
                {
                    saveTimer.Stop();
                    owner.SaveSettings();
                }

                base.OnFormClosed(e);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    saveTimer.Dispose();
                    normalFont.Dispose();
                    headerFont.Dispose();
                }

                base.Dispose(disposing);
            }
        }

        private void ChooseBarColor(bool topColor)
        {
            var initialColor = topColor ? settings.CustomTopColor : settings.CustomBottomColor;
            using (var dialog = new ColorDialog { Color = initialColor, FullOpen = true })
            {
                if (dialog.ShowDialog() == DialogResult.OK)
                {
                    SetSetting(() =>
                    {
                        if (topColor) settings.CustomTopColor = dialog.Color;
                        else settings.CustomBottomColor = dialog.Color;
                    });
                }
            }
        }

        private void SetSetting(Action update)
        {
            update();
            SaveSettings();
            ApplySettings();
        }

        private void ResetSettings()
        {
            settings.RadialBarCount = 72;
            settings.BarSpacing = 2;
            settings.ResetRadialLook();
            settings.CenteredFrequencyRange = false;
            settings.CustomTopColor = Color.FromArgb(100, 240, 220);
            settings.CustomBottomColor = Color.FromArgb(20, 110, 220);
            settings.RadialInnerSize = 246;
            settings.RadialLinkChannels = true;
            settings.RadialSpin = false;
            settings.RadialSpinSpeed = 30;
            settings.RadialSpinClockwise = true;
            settings.FloatingOpacity = 100;
            settings.BarOpacity = 100;
            settings.BarLength = 100;
            settings.FloatingLayer = 0;
            settings.ClickThroughBackground = true;
            settings.GpuAcceleration = false;
            settings.LoggingEnabled = true;
            settings.FadeSpectrumOnPlayPause = true;
            settings.RotatingCdEnabled = true;
            settings.CdSpinSpeed = 120f;
            settings.CdSpinUpMs = 1200;
            settings.CdOpacity = 100;
            settings.CdHubAlpha = 37;
            settings.CdShineAlpha = 18;
            settings.CdSpinEnabled = true;
            settings.CdKnobStyle = 0;
            settings.CdKnobSize = 14;
            settings.CdRimAlpha = 59;
            settings.CdBlurEnabled = false;
            settings.CdBlurIntensity = 50;
            settings.CdCoverWhenStopped = false;
            SaveSettings();
            ApplySettings();
        }

        private void ApplySettings()
        {
            PluginLog.Enabled = settings.LoggingEnabled;
            if (refreshTimer != null)
            {
                refreshTimer.Interval = Math.Max(20, 1000 / settings.RefreshRate);
            }

            if (floatingWindow != null) floatingWindow.ApplySettings();
        }

        private void LoadSettings()
        {
            try
            {
                var storagePath = mbApi.Setting_GetPersistentStoragePath == null
                    ? null
                    : mbApi.Setting_GetPersistentStoragePath();

                var settingsDirectory = pluginDataDirectory;
                if (!string.IsNullOrEmpty(settingsDirectory))
                {
                    try
                    {
                        Directory.CreateDirectory(settingsDirectory);
                    }
                    catch (Exception ex)
                    {
                        if (!string.IsNullOrEmpty(storagePath))
                            PluginLog.FilePath = Path.Combine(storagePath, "RotatingElementPlugin-log.txt");
                        PluginLog.Write("create RotatingElement folder", ex);
                        settingsDirectory = null;
                    }
                }

                if (string.IsNullOrEmpty(settingsDirectory)) settingsDirectory = storagePath;
                if (string.IsNullOrEmpty(settingsDirectory)) return;

                settingsFilePath = Path.Combine(settingsDirectory, "RotatingElementPlugin-settings.ini");
                PluginLog.FilePath = Path.Combine(settingsDirectory, "RotatingElementPlugin-log.txt");
                PluginLog.Info("plugin loaded; settings folder: " + settingsDirectory);

                var settingsToLoad = File.Exists(settingsFilePath) ? settingsFilePath : null;
                if (settingsToLoad == null && !string.IsNullOrEmpty(storagePath))
                {
                    var previousSettings = Path.Combine(storagePath, "RotatingElementPlugin-settings.ini");
                    var legacySettings = Path.Combine(storagePath, "SpectrumRoundPlugin-settings.ini");
                    if (File.Exists(previousSettings)) settingsToLoad = previousSettings;
                    else if (File.Exists(legacySettings)) settingsToLoad = legacySettings;
                }

                if (settingsToLoad == null)
                {
                    var importedLegacyDiscFile = LoadLegacyCdSettings(settingsDirectory);
                    if (!importedLegacyDiscFile && !string.IsNullOrEmpty(storagePath)
                        && !string.Equals(storagePath, settingsDirectory, StringComparison.OrdinalIgnoreCase))
                        importedLegacyDiscFile = LoadLegacyCdSettings(storagePath);
                    if (importedLegacyDiscFile) SaveSettings();
                    return;
                }

                float? legacyRadialInnerRatio = null;
                var hasRadialInnerSize = false;
                var hasRotatingCdSettings = false;
                foreach (var line in File.ReadAllLines(settingsToLoad))
                {
                    var separator = line.IndexOf('=');
                    if (separator < 1) continue;
                    var key = line.Substring(0, separator);
                    var value = line.Substring(separator + 1);
                    if (key.StartsWith("Radial.", StringComparison.Ordinal)) { settings.RadialLook.Load(key.Substring(7), value); continue; }
                    switch (key)
                    {
                        case "BarSpacing": int.TryParse(value, out settings.BarSpacing); break;
                        case "Sensitivity":     // old files: one value for all looks
                        case "Smoothing":
                        case "RefreshRate":
                            settings.RadialLook.Load(key, value);
                            break;
                        case "CenteredFrequencyRange": bool.TryParse(value, out settings.CenteredFrequencyRange); break;
                        case "CustomTopColor":
                            int topColor;
                            if (int.TryParse(value, out topColor)) settings.CustomTopColor = Color.FromArgb(topColor);
                            break;
                        case "CustomBottomColor":
                            int bottomColor;
                            if (int.TryParse(value, out bottomColor)) settings.CustomBottomColor = Color.FromArgb(bottomColor);
                            break;
                        case "RadialInnerSize":
                            if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out settings.RadialInnerSize)) hasRadialInnerSize = true;
                            break;
                        case "RadialInnerRatio":
                        case "CircleInnerRatio":
                            float oldInnerRatio;
                            if (float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out oldInnerRatio)) legacyRadialInnerRatio = oldInnerRatio;
                            break;
                        case "RadialLinkChannels":
                        case "CircleLinkChannels": bool.TryParse(value, out settings.RadialLinkChannels); break;
                        case "RadialSpin":
                        case "CircleSpin": bool.TryParse(value, out settings.RadialSpin); break;
                        case "RadialSpinSpeed":
                        case "CircleSpinSpeed": int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out settings.RadialSpinSpeed); break;
                        case "RadialSpinClockwise":
                        case "CircleSpinClockwise": bool.TryParse(value, out settings.RadialSpinClockwise); break;
                        case "RadialBarCount":
                        case "CircleBarCount": int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out settings.RadialBarCount); break;
                        case "FloatingEnabled": bool.TryParse(value, out settings.FloatingEnabled); break;
                        case "FloatingOpacity": int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out settings.FloatingOpacity); break;
                        case "BarOpacity": int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out settings.BarOpacity); break;
                        case "BarLength": int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out settings.BarLength); break;
                        case "FloatingTopMost":   // old setting: false -> behind other windows
                            bool oldTopMost;
                            if (bool.TryParse(value, out oldTopMost) && !oldTopMost) settings.FloatingLayer = 1;
                            break;
                        case "ClickThroughBackground": bool.TryParse(value, out settings.ClickThroughBackground); break;
                        case "GpuAcceleration": bool.TryParse(value, out settings.GpuAcceleration); break;
                        case "LoggingEnabled": bool.TryParse(value, out settings.LoggingEnabled); break;
                        case "FadeSpectrumOnPlayPause": bool.TryParse(value, out settings.FadeSpectrumOnPlayPause); break;
                        case "FloatingLayer": int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out settings.FloatingLayer); break;
                        case "FloatingX": int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out settings.FloatingX); break;
                        case "FloatingY": int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out settings.FloatingY); break;
                        case "FloatingWidth": int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out settings.FloatingWidth); break;
                        case "FloatingHeight": int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out settings.FloatingHeight); break;
                        case "RadialSegmented": settings.RadialLook.Load("Segmented", value); break;
                        case "RadialSegments": settings.RadialLook.Load("Segments", value); break;
                        case "RadialSegmentGap": settings.RadialLook.Load("SegmentGap", value); break;
                        case "RotatingCdEnabled": hasRotatingCdSettings |= bool.TryParse(value, out settings.RotatingCdEnabled); break;
                        case "CdSpinSpeed": hasRotatingCdSettings |= float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out settings.CdSpinSpeed); break;
                        case "CdSpinUpMs": hasRotatingCdSettings |= int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out settings.CdSpinUpMs); break;
                        case "CdOpacity": hasRotatingCdSettings |= int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out settings.CdOpacity); break;
                        case "CdHubAlpha": hasRotatingCdSettings |= int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out settings.CdHubAlpha); break;
                        case "CdShineAlpha": hasRotatingCdSettings |= int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out settings.CdShineAlpha); break;
                        case "CdSpinEnabled": hasRotatingCdSettings |= bool.TryParse(value, out settings.CdSpinEnabled); break;
                        case "CdKnobStyle": hasRotatingCdSettings |= int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out settings.CdKnobStyle); break;
                        case "CdKnobSize": hasRotatingCdSettings |= int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out settings.CdKnobSize); break;
                        case "CdRimAlpha": hasRotatingCdSettings |= int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out settings.CdRimAlpha); break;
                        case "CdBlurEnabled": hasRotatingCdSettings |= bool.TryParse(value, out settings.CdBlurEnabled); break;
                        case "CdBlurIntensity": hasRotatingCdSettings |= int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out settings.CdBlurIntensity); break;
                        case "CdCoverWhenStopped": hasRotatingCdSettings |= bool.TryParse(value, out settings.CdCoverWhenStopped); break;
                    }
                }

                if (settings.RadialBarCount < 8 || settings.RadialBarCount > 240) settings.RadialBarCount = 72;
                if (settings.RadialSpinSpeed < 1 || settings.RadialSpinSpeed > 720) settings.RadialSpinSpeed = 30;
                settings.FloatingOpacity = Math.Max(20, Math.Min(100, settings.FloatingOpacity));
                settings.BarOpacity = Math.Max(10, Math.Min(100, settings.BarOpacity));
                settings.BarLength = Math.Max(10, Math.Min(100, settings.BarLength));
                settings.FloatingWidth = Math.Max(SpectrumSettings.FloatingMinSize, Math.Min(SpectrumSettings.FloatingMaxSize, settings.FloatingWidth));
                settings.FloatingHeight = Math.Max(SpectrumSettings.FloatingMinSize, Math.Min(SpectrumSettings.FloatingMaxSize, settings.FloatingHeight));
                if (!hasRadialInnerSize && legacyRadialInnerRatio.HasValue
                    && legacyRadialInnerRatio.Value >= 0.05f && legacyRadialInnerRatio.Value <= 0.9f)
                {
                    var outerRadius = Math.Max(0f, Math.Min(settings.FloatingWidth, settings.FloatingHeight) / 2f - 8f);
                    settings.RadialInnerSize = (int)Math.Round(outerRadius * 2f * legacyRadialInnerRatio.Value);
                }
                settings.RadialInnerSize = Math.Max(10, Math.Min(2000, settings.RadialInnerSize));
                settings.CdSpinSpeed = Math.Max(0f, Math.Min(1440f, settings.CdSpinSpeed));
                settings.CdSpinUpMs = Math.Max(0, Math.Min(10000, settings.CdSpinUpMs));
                settings.CdOpacity = Math.Max(10, Math.Min(100, settings.CdOpacity));
                settings.CdHubAlpha = Math.Max(0, Math.Min(100, settings.CdHubAlpha));
                settings.CdShineAlpha = Math.Max(0, Math.Min(100, settings.CdShineAlpha));
                settings.CdKnobStyle = Math.Max(0, Math.Min(2, settings.CdKnobStyle));
                settings.CdKnobSize = Math.Max(5, Math.Min(40, settings.CdKnobSize));
                settings.CdRimAlpha = Math.Max(0, Math.Min(100, settings.CdRimAlpha));
                settings.CdBlurIntensity = Math.Max(0, Math.Min(100, settings.CdBlurIntensity));
                if (settings.BarSpacing < 0 || settings.BarSpacing > 20) settings.BarSpacing = 2;
                if (settings.FloatingLayer < 0 || settings.FloatingLayer > 2) settings.FloatingLayer = 0;
                settings.RadialLook.Clamp();
                var importedLegacyCdSettings = false;
                if (!hasRotatingCdSettings)
                {
                    importedLegacyCdSettings = LoadLegacyCdSettings(settingsDirectory);
                    if (!importedLegacyCdSettings && !string.IsNullOrEmpty(storagePath)
                        && !string.Equals(storagePath, settingsDirectory, StringComparison.OrdinalIgnoreCase))
                        importedLegacyCdSettings = LoadLegacyCdSettings(storagePath);
                }
                if (!string.Equals(settingsToLoad, settingsFilePath, StringComparison.Ordinal) || importedLegacyCdSettings) SaveSettings();
            }
            catch (Exception ex)
            {
                PluginLog.Write("load settings", ex);
            }
        }

        private bool LoadLegacyCdSettings(string storagePath)
        {
            var path = Path.Combine(storagePath, "FloatingCDDisc_settings.ini");
            if (!File.Exists(path)) return false;

            var enabled = true;
            var visible = true;
            try
            {
                foreach (var line in File.ReadAllLines(path))
                {
                    var separator = line.IndexOf('=');
                    if (separator <= 0) continue;
                    var key = line.Substring(0, separator).Trim();
                    var value = line.Substring(separator + 1).Trim();
                    switch (key)
                    {
                        case "enabled": enabled = value == "1"; break;
                        case "visible": visible = value == "1"; break;
                        case "spinSpeed": float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out settings.CdSpinSpeed); break;
                        case "spinUpMs": int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out settings.CdSpinUpMs); break;
                        case "opacity": int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out settings.CdOpacity); break;
                        case "hubAlpha": int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out settings.CdHubAlpha); break;
                        case "shineAlpha": int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out settings.CdShineAlpha); break;
                        case "spinEnabled": settings.CdSpinEnabled = value == "1"; break;
                        case "knobStyle": int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out settings.CdKnobStyle); break;
                        case "knobSize": int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out settings.CdKnobSize); break;
                        case "rimAlpha": int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out settings.CdRimAlpha); break;
                        case "blurEnabled": settings.CdBlurEnabled = value == "1"; break;
                        case "blurIntensity": int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out settings.CdBlurIntensity); break;
                        case "coverWhenStopped": settings.CdCoverWhenStopped = value == "1"; break;
                    }
                }

                settings.RotatingCdEnabled = enabled && visible;
                settings.CdSpinSpeed = Math.Max(0f, Math.Min(1440f, settings.CdSpinSpeed));
                settings.CdSpinUpMs = Math.Max(0, Math.Min(10000, settings.CdSpinUpMs));
                settings.CdOpacity = Math.Max(10, Math.Min(100, settings.CdOpacity));
                settings.CdHubAlpha = Math.Max(0, Math.Min(100, settings.CdHubAlpha));
                settings.CdShineAlpha = Math.Max(0, Math.Min(100, settings.CdShineAlpha));
                settings.CdKnobStyle = Math.Max(0, Math.Min(2, settings.CdKnobStyle));
                settings.CdKnobSize = Math.Max(5, Math.Min(40, settings.CdKnobSize));
                settings.CdRimAlpha = Math.Max(0, Math.Min(100, settings.CdRimAlpha));
                settings.CdBlurIntensity = Math.Max(0, Math.Min(100, settings.CdBlurIntensity));
                return true;
            }
            catch (Exception ex)
            {
                PluginLog.Write("legacy CD settings", ex);
                return false;
            }
        }

        private void EnsureRefreshTimer()
        {
            if (refreshTimer != null) return;

            if (levelReader == null) levelReader = new SpectrumRenderer(mbApi);
            refreshTimer = new System.Windows.Forms.Timer
            {
                Interval = Math.Max(20, 1000 / settings.RefreshRate)
            };
            refreshTimer.Tick += (_, __) => OnRefreshTick();
            refreshTimer.Start();
        }

        private void OnRefreshTick()
        {
            if (ticking) return;
            ticking = true;
            try
            {
                var floatingVisible = floatingWindow != null && !floatingWindow.IsDisposed;
                if (!floatingVisible) return;

                var levels = levelReader.ReadLevels();

                // Left/right balance is only needed when the radial ring shows the channels separately.
                float left = 1f, right = 1f;
                if (!settings.RadialLinkChannels)
                {
                    levelReader.ReadChannels(out left, out right);
                }

                floatingWindow.RefreshFrame(levels, levelReader.LastSource, levelReader.LastRawMax, left, right);
            }
            catch (Exception ex)
            {
                PluginLog.Write("tick", ex);   // never let an exception escape into MusicBee
            }
            finally
            {
                ticking = false;
            }
        }

        private void ToggleFloatingWindow()
        {
            if (floatingWindow != null) floatingWindow.Close();   // FormClosed handler cleans up
            else ShowFloatingWindow();
        }

        private void ShowFloatingWindow()
        {
            if (floatingWindow != null && !floatingWindow.IsDisposed) return;

            try
            {
                var window = new SpectrumFloatingWindow(mbApi, settings, ShowSettingsWindow, SaveSettings);
                floatingWindow = window;
                window.FormClosed += (_, __) =>
                {
                    if (ReferenceEquals(floatingWindow, window)) floatingWindow = null;
                    UpdateToolsMenuText(false);
                    if (floatingWindow == null) StopRefreshTimer();
                };
                window.Show();
                window.SetArtwork(currentArtworkBase64);
                window.SetPlaying(isPlaying);
                UpdateToolsMenuText(true);
                EnsureRefreshTimer();
                PluginLog.Info("floating window shown");
            }
            catch (Exception ex)
            {
                PluginLog.Write("ShowFloatingWindow", ex);
                floatingWindow = null;
            }
        }

        private void ResetFloatingPlacement()
        {
            settings.FloatingX = int.MinValue;
            settings.FloatingY = int.MinValue;
            settings.FloatingWidth = SpectrumSettings.FloatingDefaultSize;
            settings.FloatingHeight = SpectrumSettings.FloatingDefaultSize;
            SaveSettings();
            if (floatingWindow != null) floatingWindow.ResetPlacement();
        }

        private void StopRefreshTimer()
        {
            if (refreshTimer != null)
            {
                refreshTimer.Stop();
                refreshTimer.Dispose();
                refreshTimer = null;
            }

            if (levelReader != null) levelReader.Dispose();
            levelReader = null;
        }

        public void Close(PluginCloseReason reason)
        {
            if (settingsWindow != null && !settingsWindow.IsDisposed) settingsWindow.Close();
            settingsWindow = null;
            if (floatingWindow != null && !floatingWindow.IsDisposed) floatingWindow.Close();
            floatingWindow = null;
            StopRefreshTimer();
            if (artworkRetryTimer != null)
            {
                artworkRetryTimer.Dispose();
                artworkRetryTimer = null;
            }
            if (dependencyResolver != null)
            {
                AppDomain.CurrentDomain.AssemblyResolve -= dependencyResolver;
                dependencyResolver = null;
            }
        }

        public void Uninstall()
        {
            Close(PluginCloseReason.UserDisabled);
        }

        public void ReceiveNotification(string sourceFileUrl, NotificationType type)
        {
            switch (type)
            {
                case NotificationType.PluginStartup:
                    UpdatePlaybackState();
                    LoadArtwork(trackSequence, 0);
                    break;
                case NotificationType.PlayStateChanged:
                    UpdatePlaybackState();
                    break;
                case NotificationType.TrackChanged:
                    trackSequence++;
                    if (floatingWindow != null) floatingWindow.OnCdTrackChanged();
                    UpdatePlaybackState();
                    LoadArtwork(trackSequence, 0);
                    break;
                case NotificationType.NowPlayingArtworkReady:
                    LoadArtwork(trackSequence, 4);
                    break;
                case NotificationType.ShutdownStarted:
                    if (artworkRetryTimer != null)
                    {
                        artworkRetryTimer.Dispose();
                        artworkRetryTimer = null;
                    }
                    break;
            }
        }

        private void UpdatePlaybackState()
        {
            try
            {
                isPlaying = mbApi.Player_GetPlayState != null
                    && mbApi.Player_GetPlayState() == PlayState.Playing;
                if (floatingWindow != null) floatingWindow.SetPlaying(isPlaying);
            }
            catch (Exception ex)
            {
                PluginLog.Write("CD play state", ex);
            }
        }

        private void LoadArtwork(int sequence, int attempt)
        {
            if (sequence != trackSequence) return;
            if (artworkRetryTimer != null)
            {
                artworkRetryTimer.Dispose();
                artworkRetryTimer = null;
            }

            string artwork = null;
            try
            {
                if (mbApi.NowPlaying_GetArtwork != null) artwork = mbApi.NowPlaying_GetArtwork();
                if (string.IsNullOrEmpty(artwork) && mbApi.NowPlaying_GetDownloadedArtwork != null)
                    artwork = mbApi.NowPlaying_GetDownloadedArtwork();
            }
            catch (Exception ex)
            {
                PluginLog.Write("CD artwork", ex);
            }

            if (sequence != trackSequence) return;
            currentArtworkBase64 = artwork;
            if (floatingWindow != null) floatingWindow.SetArtwork(artwork);

            if (string.IsNullOrEmpty(artwork) && attempt < 4)
            {
                var nextAttempt = attempt + 1;
                artworkRetryTimer = new System.Threading.Timer(
                    _ => LoadArtwork(sequence, nextAttempt), null, 800 * nextAttempt, Timeout.Infinite);
            }
        }

        public bool Configure(IntPtr panelHandle)
        {
            return false;
        }

        public void SaveSettings()
        {
            if (string.IsNullOrEmpty(settingsFilePath)) return;

            try
            {
                var settingsDirectory = Path.GetDirectoryName(settingsFilePath);
                if (!string.IsNullOrEmpty(settingsDirectory)) Directory.CreateDirectory(settingsDirectory);
                File.WriteAllLines(settingsFilePath, new[]
                {
                    "BarSpacing=" + settings.BarSpacing.ToString(CultureInfo.InvariantCulture),
                    "CenteredFrequencyRange=" + settings.CenteredFrequencyRange,
                    "CustomTopColor=" + settings.CustomTopColor.ToArgb().ToString(CultureInfo.InvariantCulture),
                    "CustomBottomColor=" + settings.CustomBottomColor.ToArgb().ToString(CultureInfo.InvariantCulture),
                    "RadialInnerSize=" + settings.RadialInnerSize.ToString(CultureInfo.InvariantCulture),
                    "RadialBarCount=" + settings.RadialBarCount.ToString(CultureInfo.InvariantCulture),
                    "RadialLinkChannels=" + settings.RadialLinkChannels,
                    "RadialSpin=" + settings.RadialSpin,
                    "RadialSpinSpeed=" + settings.RadialSpinSpeed.ToString(CultureInfo.InvariantCulture),
                    "RadialSpinClockwise=" + settings.RadialSpinClockwise,
                    "FloatingEnabled=" + settings.FloatingEnabled,
                    "FloatingOpacity=" + settings.FloatingOpacity.ToString(CultureInfo.InvariantCulture),
                    "BarOpacity=" + settings.BarOpacity.ToString(CultureInfo.InvariantCulture),
                    "BarLength=" + settings.BarLength.ToString(CultureInfo.InvariantCulture),
                    "FloatingLayer=" + settings.FloatingLayer.ToString(CultureInfo.InvariantCulture),
                    "ClickThroughBackground=" + settings.ClickThroughBackground,
                    "GpuAcceleration=" + settings.GpuAcceleration,
                    "LoggingEnabled=" + settings.LoggingEnabled,
                    "FadeSpectrumOnPlayPause=" + settings.FadeSpectrumOnPlayPause,
                    "FloatingX=" + settings.FloatingX.ToString(CultureInfo.InvariantCulture),
                    "FloatingY=" + settings.FloatingY.ToString(CultureInfo.InvariantCulture),
                    "FloatingWidth=" + settings.FloatingWidth.ToString(CultureInfo.InvariantCulture),
                    "FloatingHeight=" + settings.FloatingHeight.ToString(CultureInfo.InvariantCulture),
                    "RotatingCdEnabled=" + settings.RotatingCdEnabled,
                    "CdSpinSpeed=" + settings.CdSpinSpeed.ToString(CultureInfo.InvariantCulture),
                    "CdSpinUpMs=" + settings.CdSpinUpMs.ToString(CultureInfo.InvariantCulture),
                    "CdOpacity=" + settings.CdOpacity.ToString(CultureInfo.InvariantCulture),
                    "CdHubAlpha=" + settings.CdHubAlpha.ToString(CultureInfo.InvariantCulture),
                    "CdShineAlpha=" + settings.CdShineAlpha.ToString(CultureInfo.InvariantCulture),
                    "CdSpinEnabled=" + settings.CdSpinEnabled,
                    "CdKnobStyle=" + settings.CdKnobStyle.ToString(CultureInfo.InvariantCulture),
                    "CdKnobSize=" + settings.CdKnobSize.ToString(CultureInfo.InvariantCulture),
                    "CdRimAlpha=" + settings.CdRimAlpha.ToString(CultureInfo.InvariantCulture),
                    "CdBlurEnabled=" + settings.CdBlurEnabled,
                    "CdBlurIntensity=" + settings.CdBlurIntensity.ToString(CultureInfo.InvariantCulture),
                    "CdCoverWhenStopped=" + settings.CdCoverWhenStopped
                }
                .Concat(settings.RadialLook.Lines("Radial"))
                );
            }
            catch (Exception ex)
            {
                PluginLog.Write("save settings", ex);
            }
        }
    }

    internal sealed class RotatingCdDisc : IDisposable
    {
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private Bitmap artwork;
        private Bitmap scaledArtwork;
        private int scaledArtworkSize;
        private string lastArtwork;
        private float angle;
        private float spin;
        private float cover;
        private bool playing;
        private long lastTicks;
        private D2D.Bitmap direct2DArtwork;
        private D2D.BitmapBrush direct2DArtworkBrush;
        private D2D.SolidColorBrush direct2DBrush;
        private D2D.GeometryGroup direct2DRingGeometry;
        private D2D.EllipseGeometry direct2DCoverGeometry;
        private D2D.Geometry direct2DShineOne;
        private D2D.Geometry direct2DShineTwo;
        private int direct2DGeometrySize;
        private float direct2DCenterX;
        private float direct2DCenterY;
        private int direct2DArtworkSize;

        public bool HasArtwork { get { return artwork != null; } }
        public bool CoverVisible { get { return cover >= 0.996f; } }

        public void SetArtwork(string base64)
        {
            if (string.Equals(base64, lastArtwork, StringComparison.Ordinal)) return;

            Bitmap decoded = null;
            try
            {
                if (!string.IsNullOrEmpty(base64))
                {
                    using (var stream = new MemoryStream(Convert.FromBase64String(base64)))
                    using (var image = Image.FromStream(stream))
                    {
                        decoded = new Bitmap(image);
                    }
                }
            }
            catch (Exception ex)
            {
                PluginLog.Write("decode CD artwork", ex);
            }

            if (artwork != null) artwork.Dispose();
            if (scaledArtwork != null) scaledArtwork.Dispose();
            ResetDirect2DResources();
            artwork = decoded;
            scaledArtwork = null;
            scaledArtworkSize = 0;
            lastArtwork = base64;
        }

        public void SetPlaying(bool value)
        {
            playing = value;
        }

        public void OnTrackChanged()
        {
            angle = 0f;
            spin = 0f;
            cover = 0f;
            lastTicks = clock.ElapsedTicks;
        }

        public void Draw(Graphics g, float cx, float cy, float diameter, SpectrumSettings settings, float playbackFade)
        {
            if (!settings.RotatingCdEnabled || artwork == null || diameter < 6f) return;

            Advance(settings);
            var opacity = Math.Max(0f, Math.Min(1f, settings.CdOpacity / 100f)) * playbackFade;
            var faceAlpha = opacity * (1f - cover);
            var coverAlpha = opacity * cover;

            if (faceAlpha > 0.001f)
            {
                var blur = settings.CdBlurEnabled
                    ? Math.Min(90f, settings.CdSpinSpeed * spin * settings.CdBlurIntensity / 400f)
                    : 0f;
                var copies = blur < 0.6f ? 1 : Math.Min(4, (int)Math.Ceiling(blur / 1.2f) + 1);
                DrawArtworkRings(g, cx, cy, diameter, blur, copies, faceAlpha);
            }

            if (coverAlpha > 0.001f) DrawRoundCover(g, cx, cy, diameter, coverAlpha);
            if (faceAlpha > 0.001f) DrawHub(g, cx, cy, diameter, settings, faceAlpha);
            DrawRim(g, cx, cy, diameter, settings.CdRimAlpha, opacity);
            if (faceAlpha > 0.001f) DrawShine(g, cx, cy, diameter, settings.CdShineAlpha, faceAlpha);
            if (faceAlpha > 0.001f && settings.CdKnobStyle > 0)
                DrawKnob(g, cx, cy, diameter, settings.CdKnobStyle, settings.CdKnobSize, faceAlpha);
        }

        public void DrawDirect2D(D2D.DeviceContextRenderTarget target, D2D.Factory factory,
            float cx, float cy, float diameter, SpectrumSettings settings, float playbackFade)
        {
            if (!settings.RotatingCdEnabled || artwork == null || diameter < 6f) return;

            Advance(settings);
            EnsureDirect2DResources(target, factory, cx, cy, diameter);
            var opacity = Math.Max(0f, Math.Min(1f, settings.CdOpacity / 100f)) * playbackFade;
            var faceAlpha = opacity * (1f - cover);
            var coverAlpha = opacity * cover;
            var outerRadius = diameter / 2f - 2f;
            var holeRadius = diameter * 0.065f;

            if (faceAlpha > 0.001f)
            {
                var blur = settings.CdBlurEnabled
                    ? Math.Min(90f, settings.CdSpinSpeed * spin * settings.CdBlurIntensity / 400f)
                    : 0f;
                var copies = blur < 0.6f ? 1 : Math.Min(4, (int)Math.Ceiling(blur / 1.2f) + 1);
                direct2DArtworkBrush.Opacity = faceAlpha / copies;
                for (var i = 0; i < copies; i++)
                {
                    var degrees = angle - (copies == 1 ? 0f : blur * i / (copies - 1f));
                    var transform = target.Transform;
                    try
                    {
                        SetDirect2DArtworkTransform(target, cx, cy, direct2DArtworkSize, degrees);
                        target.FillGeometry(direct2DRingGeometry, direct2DArtworkBrush);
                    }
                    finally
                    {
                        target.Transform = transform;
                    }
                }
            }

            if (coverAlpha > 0.001f)
            {
                direct2DArtworkBrush.Opacity = coverAlpha;
                var transform = target.Transform;
                try
                {
                    SetDirect2DArtworkTransform(target, cx, cy, direct2DArtworkSize, 0f);
                    target.FillGeometry(direct2DCoverGeometry, direct2DArtworkBrush);
                }
                finally
                {
                    target.Transform = transform;
                }
            }

            if (faceAlpha > 0.001f)
            {
                var hubRadius = diameter * 0.15f;
                SetDirect2DColor(Color.FromArgb((int)Math.Round(settings.CdHubAlpha * 2.55f * faceAlpha), 235, 238, 245));
                if (settings.CdHubAlpha > 0)
                    target.FillEllipse(new D2D.Ellipse(new D2DRaw.RawVector2(cx, cy), hubRadius, hubRadius), direct2DBrush);

                if (settings.CdHubAlpha > 0)
                {
                    SetDirect2DColor(Color.FromArgb((int)(110 * faceAlpha), 90, 90, 95));
                    target.DrawEllipse(new D2D.Ellipse(new D2DRaw.RawVector2(cx, cy), hubRadius, hubRadius), direct2DBrush, 1f);
                }
                SetDirect2DColor(Color.FromArgb((int)(170 * faceAlpha), 60, 60, 65));
                target.DrawEllipse(new D2D.Ellipse(new D2DRaw.RawVector2(cx, cy), holeRadius, holeRadius), direct2DBrush, 1.2f);
            }

            var rimAlpha = (int)Math.Round(settings.CdRimAlpha * 2.55f * opacity);
            if (rimAlpha > 0)
            {
                SetDirect2DColor(Color.FromArgb(rimAlpha, 255, 255, 255));
                target.DrawEllipse(new D2D.Ellipse(new D2DRaw.RawVector2(cx, cy), outerRadius, outerRadius), direct2DBrush, 1.5f);
            }

            if (faceAlpha > 0.001f)
            {
                var shineAlpha = (int)Math.Round(settings.CdShineAlpha * 2.55f * faceAlpha);
                if (shineAlpha > 0)
                {
                    SetDirect2DColor(Color.FromArgb(shineAlpha, 255, 255, 255));
                    target.FillGeometry(direct2DShineOne, direct2DBrush);
                    target.FillGeometry(direct2DShineTwo, direct2DBrush);
                }

                if (settings.CdKnobStyle > 0)
                    DrawKnobDirect2D(target, cx, cy, diameter, settings.CdKnobStyle, settings.CdKnobSize, faceAlpha);
            }
        }

        public void ClearGpuCenter(Graphics g, float cx, float cy, float diameter, SpectrumSettings settings,
            float playbackFade)
        {
            if (settings.ClickThroughBackground || !settings.RotatingCdEnabled || artwork == null || CoverVisible) return;

            var holeRadius = diameter * 0.065f;
            var oldMode = g.CompositingMode;
            try
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                using (var clear = new SolidBrush(Color.Transparent))
                    g.FillEllipse(clear, cx - holeRadius, cy - holeRadius, holeRadius * 2f, holeRadius * 2f);
            }
            finally
            {
                g.CompositingMode = oldMode;
            }

            var opacity = Math.Max(0f, Math.Min(1f, settings.CdOpacity / 100f)) * (1f - cover) * playbackFade;
            using (var pen = new Pen(Color.FromArgb((int)(170 * opacity), 60, 60, 65), 1.2f))
                g.DrawEllipse(pen, cx - holeRadius, cy - holeRadius, holeRadius * 2f, holeRadius * 2f);
        }

        private void Advance(SpectrumSettings settings)
        {
            var now = clock.ElapsedTicks;
            var dt = lastTicks == 0 ? 0.0 : (now - lastTicks) / (double)Stopwatch.Frequency;
            lastTicks = now;
            dt = Math.Max(0.0, Math.Min(0.25, dt));

            var wantSpin = playing && settings.CdSpinEnabled;
            var target = wantSpin ? 1.0 : 0.0;
            if (settings.CdSpinUpMs <= 0) spin = (float)target;
            else
            {
                var k = 1.0 - Math.Exp(-3.0 * dt / (settings.CdSpinUpMs / 1000.0));
                spin += (float)((target - spin) * k);
            }
            if (!wantSpin && spin < 0.003f) spin = 0f;

            angle = (angle + settings.CdSpinSpeed * spin * (float)dt) % 360f;
            var settling = settings.CdCoverWhenStopped && !wantSpin && spin < 0.08f;
            var upright = true;
            if (settling)
            {
                var remaining = angle <= 0.3f ? 0f : 360f - angle;
                if (remaining <= 0.3f) angle = 0f;
                else
                {
                    var step = Math.Min(remaining, Math.Min(90f, Math.Max(12f, remaining * 0.8f)) * (float)dt);
                    angle += step;
                    if (angle >= 360f) angle = 0f;
                    upright = false;
                }
            }

            var coverTarget = settling && upright ? 1f : 0f;
            cover += (coverTarget - cover) * (float)(1.0 - Math.Exp(-3.0 * dt / 0.6));
            if (Math.Abs(cover - coverTarget) < 0.004f) cover = coverTarget;
        }

        private void DrawArtworkRings(Graphics g, float cx, float cy, float diameter, float blur, int copies, float alpha)
        {
            var imageSize = Math.Max(1, (int)Math.Round(diameter));
            EnsureScaledArtwork(imageSize);

            var outer = new RectangleF(cx - diameter / 2f + 2f, cy - diameter / 2f + 2f, diameter - 4f, diameter - 4f);
            var holeRadius = diameter * 0.065f;
            using (var clip = new GraphicsPath(FillMode.Alternate))
            using (var attributes = CreateImageAttributes(alpha))
            {
                clip.AddEllipse(outer);
                clip.AddEllipse(cx - holeRadius, cy - holeRadius, holeRadius * 2f, holeRadius * 2f);
                var state = g.Save();
                try
                {
                    g.SetClip(clip, CombineMode.Intersect);
                    g.InterpolationMode = InterpolationMode.Bilinear;
                    var destination = new RectangleF(cx - diameter / 2f, cy - diameter / 2f, diameter, diameter);
                    for (var i = 0; i < copies; i++)
                    {
                        var degrees = angle - (copies == 1 ? 0f : blur * i / (copies - 1f));
                        var copyState = g.Save();
                        try
                        {
                            g.TranslateTransform(cx, cy);
                            g.RotateTransform(degrees);
                            g.TranslateTransform(-cx, -cy);
                            g.DrawImage(scaledArtwork, Rectangle.Round(destination), 0, 0, imageSize, imageSize, GraphicsUnit.Pixel, attributes);
                        }
                        finally
                        {
                            g.Restore(copyState);
                        }
                    }
                }
                finally
                {
                    g.Restore(state);
                }
            }
        }

        private void DrawRoundCover(Graphics g, float cx, float cy, float diameter, float alpha)
        {
            var disc = new RectangleF(cx - diameter / 2f + 2f, cy - diameter / 2f + 2f, diameter - 4f, diameter - 4f);
            using (var clip = new GraphicsPath())
            using (var attributes = CreateImageAttributes(alpha))
            {
                clip.AddEllipse(disc);
                var state = g.Save();
                try
                {
                    g.SetClip(clip, CombineMode.Intersect);
                    var imageSize = Math.Max(1, (int)Math.Round(diameter));
                    EnsureScaledArtwork(imageSize);
                    g.DrawImage(scaledArtwork, Rectangle.Round(disc), 0, 0, imageSize, imageSize, GraphicsUnit.Pixel, attributes);
                }
                finally
                {
                    g.Restore(state);
                }
            }
        }

        private void EnsureScaledArtwork(int imageSize)
        {
            if (scaledArtwork != null && scaledArtworkSize == imageSize) return;
            if (scaledArtwork != null) scaledArtwork.Dispose();
            scaledArtwork = new Bitmap(imageSize, imageSize, PixelFormat.Format32bppPArgb);
            using (var scale = Graphics.FromImage(scaledArtwork))
            {
                scale.InterpolationMode = InterpolationMode.HighQualityBicubic;
                var side = Math.Min(artwork.Width, artwork.Height);
                scale.DrawImage(artwork, new Rectangle(0, 0, imageSize, imageSize),
                    new Rectangle((artwork.Width - side) / 2, (artwork.Height - side) / 2, side, side),
                    GraphicsUnit.Pixel);
            }
            scaledArtworkSize = imageSize;
        }

        private void EnsureDirect2DResources(D2D.DeviceContextRenderTarget target, D2D.Factory factory,
            float cx, float cy, float diameter)
        {
            var imageSize = Math.Max(1, (int)Math.Round(diameter));
            EnsureScaledArtwork(imageSize);
            if (direct2DArtwork == null || direct2DArtworkSize != imageSize)
            {
                if (direct2DArtworkBrush != null) direct2DArtworkBrush.Dispose();
                if (direct2DArtwork != null) direct2DArtwork.Dispose();
                var area = new Rectangle(0, 0, imageSize, imageSize);
                var data = scaledArtwork.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
                try
                {
                    var properties = new D2D.BitmapProperties(
                        new D2D.PixelFormat(D2DX.Format.B8G8R8A8_UNorm, D2D.AlphaMode.Premultiplied));
                    direct2DArtwork = new D2D.Bitmap(target, new SharpDX.Size2(imageSize, imageSize),
                        new SharpDX.DataPointer(data.Scan0, data.Stride), data.Stride, properties);
                }
                finally
                {
                    scaledArtwork.UnlockBits(data);
                }
                direct2DArtworkBrush = new D2D.BitmapBrush(target, direct2DArtwork);
                direct2DArtworkSize = imageSize;
            }

            if (direct2DRingGeometry != null && direct2DGeometrySize == imageSize
                && direct2DCenterX == cx && direct2DCenterY == cy) return;
            DisposeDirect2DGeometry();
            var outerRadius = diameter / 2f - 2f;
            var holeRadius = diameter * 0.065f;
            using (var outer = new D2D.EllipseGeometry(factory,
                new D2D.Ellipse(new D2DRaw.RawVector2(cx, cy), outerRadius, outerRadius)))
            using (var hole = new D2D.EllipseGeometry(factory,
                new D2D.Ellipse(new D2DRaw.RawVector2(cx, cy), holeRadius, holeRadius)))
            {
                direct2DRingGeometry = new D2D.GeometryGroup(factory, D2D.FillMode.Alternate,
                    new D2D.Geometry[] { outer, hole });
            }
            direct2DCoverGeometry = new D2D.EllipseGeometry(factory,
                new D2D.Ellipse(new D2DRaw.RawVector2(cx, cy), outerRadius, outerRadius));
            var shineInner = holeRadius;
            direct2DShineOne = CreateAnnularSector(factory, cx, cy, outerRadius, shineInner, -70f, 38f);
            direct2DShineTwo = CreateAnnularSector(factory, cx, cy, outerRadius, shineInner, 110f, 38f);
            direct2DBrush = new D2D.SolidColorBrush(target, new D2DRaw.RawColor4(1f, 1f, 1f, 1f));
            direct2DGeometrySize = imageSize;
            direct2DCenterX = cx;
            direct2DCenterY = cy;
        }

        private static D2D.PathGeometry CreateAnnularSector(D2D.Factory factory, float cx, float cy,
            float outerRadius, float innerRadius, float startDegrees, float sweepDegrees)
        {
            const int steps = 16;
            var points = new D2DRaw.RawVector2[(steps + 1) * 2];
            for (var i = 0; i <= steps; i++)
            {
                var angle = (startDegrees + sweepDegrees * i / steps) * Math.PI / 180.0;
                points[i] = new D2DRaw.RawVector2(
                    (float)(cx + outerRadius * Math.Cos(angle)),
                    (float)(cy + outerRadius * Math.Sin(angle)));
            }
            for (var i = 0; i <= steps; i++)
            {
                var angle = (startDegrees + sweepDegrees * (steps - i) / steps) * Math.PI / 180.0;
                points[steps + 1 + i] = new D2DRaw.RawVector2(
                    (float)(cx + innerRadius * Math.Cos(angle)),
                    (float)(cy + innerRadius * Math.Sin(angle)));
            }

            var geometry = new D2D.PathGeometry(factory);
            using (var sink = geometry.Open())
            {
                sink.BeginFigure(points[0], D2D.FigureBegin.Filled);
                for (var i = 1; i < points.Length; i++) sink.AddLine(points[i]);
                sink.EndFigure(D2D.FigureEnd.Closed);
                sink.Close();
            }
            return geometry;
        }

        private void SetDirect2DArtworkTransform(D2D.DeviceContextRenderTarget target,
            float cx, float cy, int imageSize, float degrees)
        {
            direct2DArtworkBrush.Transform = new D2DRaw.RawMatrix3x2(
                1f, 0f, 0f, 1f, cx - imageSize / 2f, cy - imageSize / 2f);
            var radians = degrees * (float)(Math.PI / 180.0);
            var cos = (float)Math.Cos(radians);
            var sin = (float)Math.Sin(radians);
            target.Transform = new D2DRaw.RawMatrix3x2(
                cos, sin, -sin, cos, cx - cos * cx + sin * cy, cy - sin * cx - cos * cy);
        }

        private void SetDirect2DColor(Color color)
        {
            direct2DBrush.Color = new D2DRaw.RawColor4(
                color.R / 255f, color.G / 255f, color.B / 255f, color.A / 255f);
        }

        private void DrawKnobDirect2D(D2D.DeviceContextRenderTarget target, float cx, float cy,
            float diameter, int style, int size, float opacity)
        {
            var radius = (diameter - 4f) * size / 200f;
            if (radius < 3f) return;
            var gold = style == 2;
            SetDirect2DColor(Color.FromArgb((int)(100 * opacity), 0, 0, 0));
            target.FillEllipse(new D2D.Ellipse(new D2DRaw.RawVector2(cx + 1f, cy + 2f), radius, radius), direct2DBrush);

            var edge = gold ? Color.FromArgb(255, 92, 66, 28) : Color.FromArgb(255, 75, 78, 88);
            var center = gold ? Color.FromArgb(255, 242, 211, 145) : Color.FromArgb(255, 238, 241, 245);
            SetDirect2DColor(Color.FromArgb((int)(255 * opacity), edge));
            target.FillEllipse(new D2D.Ellipse(new D2DRaw.RawVector2(cx, cy), radius, radius), direct2DBrush);
            SetDirect2DColor(Color.FromArgb((int)(255 * opacity), center));
            target.FillEllipse(new D2D.Ellipse(new D2DRaw.RawVector2(cx - radius * 0.12f, cy - radius * 0.12f),
                radius * 0.72f, radius * 0.72f), direct2DBrush);
            SetDirect2DColor(Color.FromArgb((int)(190 * opacity), 255, 255, 255));
            target.DrawEllipse(new D2D.Ellipse(new D2DRaw.RawVector2(cx, cy), radius, radius), direct2DBrush, 1f);
        }

        private void DisposeDirect2DGeometry()
        {
            if (direct2DRingGeometry != null) direct2DRingGeometry.Dispose();
            if (direct2DCoverGeometry != null) direct2DCoverGeometry.Dispose();
            if (direct2DShineOne != null) direct2DShineOne.Dispose();
            if (direct2DShineTwo != null) direct2DShineTwo.Dispose();
            if (direct2DBrush != null) direct2DBrush.Dispose();
            direct2DRingGeometry = null;
            direct2DCoverGeometry = null;
            direct2DShineOne = null;
            direct2DShineTwo = null;
            direct2DBrush = null;
            direct2DGeometrySize = 0;
        }

        public void ResetDirect2DResources()
        {
            DisposeDirect2DGeometry();
            if (direct2DArtworkBrush != null) direct2DArtworkBrush.Dispose();
            if (direct2DArtwork != null) direct2DArtwork.Dispose();
            direct2DArtworkBrush = null;
            direct2DArtwork = null;
            direct2DArtworkSize = 0;
        }

        private static ImageAttributes CreateImageAttributes(float alpha)
        {
            var attributes = new ImageAttributes();
            var matrix = new ColorMatrix { Matrix33 = alpha };
            attributes.SetColorMatrix(matrix, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
            return attributes;
        }

        private static void DrawHub(Graphics g, float cx, float cy, float diameter, SpectrumSettings settings, float opacity)
        {
            var hubRadius = diameter * 0.15f;
            var holeRadius = diameter * 0.065f;
            var hubAlpha = (int)Math.Round(settings.CdHubAlpha * 2.55f * opacity);
            if (hubAlpha > 0)
            {
                using (var brush = new SolidBrush(Color.FromArgb(hubAlpha, 235, 238, 245)))
                    g.FillEllipse(brush, cx - hubRadius, cy - hubRadius, hubRadius * 2f, hubRadius * 2f);
            }

            var oldMode = g.CompositingMode;
            try
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                using (var clear = new SolidBrush(Color.Transparent))
                    g.FillEllipse(clear, cx - holeRadius, cy - holeRadius, holeRadius * 2f, holeRadius * 2f);
            }
            finally
            {
                g.CompositingMode = oldMode;
            }

            if (settings.CdHubAlpha > 0)
            {
                using (var pen = new Pen(Color.FromArgb((int)(110 * opacity), 90, 90, 95), 1f))
                    g.DrawEllipse(pen, cx - hubRadius, cy - hubRadius, hubRadius * 2f, hubRadius * 2f);
            }
            using (var pen = new Pen(Color.FromArgb((int)(170 * opacity), 60, 60, 65), 1.2f))
                g.DrawEllipse(pen, cx - holeRadius, cy - holeRadius, holeRadius * 2f, holeRadius * 2f);
        }

        private static void DrawRim(Graphics g, float cx, float cy, float diameter, int strength, float opacity)
        {
            var alpha = (int)Math.Round(strength * 2.55f * opacity);
            if (alpha <= 0) return;
            using (var pen = new Pen(Color.FromArgb(alpha, 255, 255, 255), 1.5f))
                g.DrawEllipse(pen, cx - diameter / 2f + 2f, cy - diameter / 2f + 2f, diameter - 4f, diameter - 4f);
        }

        private static void DrawShine(Graphics g, float cx, float cy, float diameter, int strength, float opacity)
        {
            var alpha = (int)Math.Round(strength * 2.55f * opacity);
            if (alpha <= 0) return;
            var disc = new RectangleF(cx - diameter / 2f + 2f, cy - diameter / 2f + 2f, diameter - 4f, diameter - 4f);
            var holeRadius = diameter * 0.065f;
            using (var clip = new GraphicsPath(FillMode.Alternate))
            using (var brush = new SolidBrush(Color.FromArgb(alpha, 255, 255, 255)))
            {
                clip.AddEllipse(disc);
                clip.AddEllipse(cx - holeRadius, cy - holeRadius, holeRadius * 2f, holeRadius * 2f);
                var state = g.Save();
                try
                {
                    g.SetClip(clip, CombineMode.Intersect);
                    using (var wedge = new GraphicsPath())
                    {
                        wedge.AddPie(disc.X, disc.Y, disc.Width, disc.Height, -70f, 38f);
                        g.FillPath(brush, wedge);
                        wedge.Reset();
                        wedge.AddPie(disc.X, disc.Y, disc.Width, disc.Height, 110f, 38f);
                        g.FillPath(brush, wedge);
                    }
                }
                finally
                {
                    g.Restore(state);
                }
            }
        }

        private static void DrawKnob(Graphics g, float cx, float cy, float diameter, int style, int size, float opacity)
        {
            var radius = (diameter - 4f) * size / 200f;
            if (radius < 3f) return;
            var bounds = new RectangleF(cx - radius, cy - radius, radius * 2f, radius * 2f);
            var gold = style == 2;
            var center = Color.FromArgb((int)(255 * opacity), gold ? 242 : 238, gold ? 211 : 241, gold ? 145 : 245);
            var edge = Color.FromArgb((int)(255 * opacity), gold ? 92 : 75, gold ? 66 : 78, gold ? 28 : 88);
            using (var shadow = new SolidBrush(Color.FromArgb((int)(100 * opacity), 0, 0, 0)))
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(bounds.X + 1f, bounds.Y + 2f, bounds.Width, bounds.Height);
                g.FillPath(shadow, path);
            }
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(bounds);
                using (var brush = new PathGradientBrush(path)
                {
                    CenterColor = center,
                    SurroundColors = new[] { edge }
                })
                using (var pen = new Pen(Color.FromArgb((int)(190 * opacity), 255, 255, 255), 1f))
                {
                    g.FillEllipse(brush, bounds);
                    g.DrawEllipse(pen, bounds);
                }
            }
        }

        public void Dispose()
        {
            ResetDirect2DResources();
            if (artwork != null) artwork.Dispose();
            if (scaledArtwork != null) scaledArtwork.Dispose();
            artwork = null;
            scaledArtwork = null;
        }
    }

    internal sealed class SpectrumRenderer : IDisposable
    {
        private readonly Plugin.MusicBeeApiInterface api;
        private readonly object syncRoot = new object();
        private readonly RotatingCdDisc rotatingCd = new RotatingCdDisc();
        private readonly Stopwatch spectrumFadeClock = Stopwatch.StartNew();
        private SpectrumSettings settings;
        private float[] currentSpectrum = new float[64];
        private long lastSpectrumFadeTicks;
        private float spectrumPlaybackFade;
        private bool playing;

        public SpectrumRenderer(Plugin.MusicBeeApiInterface api)
        {
            this.api = api;
        }

        public void SetSettings(SpectrumSettings value)
        {
            settings = value;
        }

        public void SetArtwork(string base64)
        {
            rotatingCd.SetArtwork(base64);
        }

        public bool HasArtwork
        {
            get { return rotatingCd.HasArtwork; }
        }

        public void SetPlaying(bool playing)
        {
            if (this.playing != playing)
            {
                this.playing = playing;
                lastSpectrumFadeTicks = spectrumFadeClock.ElapsedTicks;
                if (playing && settings != null && settings.FadeSpectrumOnPlayPause)
                {
                    lock (syncRoot)
                    {
                        Array.Clear(currentSpectrum, 0, currentSpectrum.Length);
                    }
                }
            }
            rotatingCd.SetPlaying(playing);
        }

        public void OnTrackChanged()
        {
            rotatingCd.OnTrackChanged();
        }

        public void Dispose()
        {
            rotatingCd.Dispose();
            DisposeDirect2D();
        }

        private string lastSource = string.Empty;
        private bool spectrumWorked;

        public string LastSource = "-";
        public float LastRawMax;

        // Reads one frame of levels from MusicBee. The slower fallbacks (sound graph, peak) are only used
        // while the spectrum has never delivered anything; pauses / silence just give zeros.
        public float[] ReadLevels()
        {
            float[] values = null;
            var source = "none";
            try
            {
                values = GetSpectrumLevels();
                if (values != null && HasSignal(values))
                {
                    source = "spectrum";
                    spectrumWorked = true;
                }
                else if (spectrumWorked)
                {
                    values = null;
                    source = "silence";
                }
                else
                {
                    values = GetGraphLevels();
                    if (values != null && HasSignal(values))
                    {
                        source = "graph";
                    }
                    else
                    {
                        values = GetPeakLevels();
                        if (values != null && HasSignal(values)) source = "peak";
                        else values = null;
                    }
                }
            }
            catch (Exception ex)
            {
                PluginLog.Write("ReadLevels", ex);
                values = null;
            }

            var rawMax = 0f;
            if (values != null)
            {
                foreach (var value in values)
                {
                    if (!float.IsNaN(value) && !float.IsInfinity(value)) rawMax = Math.Max(rawMax, Math.Abs(value));
                }
            }

            LastSource = source;
            LastRawMax = rawMax;
            if (source != lastSource)
            {
                lastSource = source;
                PluginLog.Info("level source: " + source + " (max " + rawMax.ToString("0.0000", CultureInfo.InvariantCulture) + ")");
            }

            return values ?? new float[64];
        }

        // ---- spin and left/right split -------------------------------------------------------
        private float spinAngle;                 // radians, added to every bar angle
        private int spinStamp = Environment.TickCount;
        private float chanLeft = 1f, chanRight = 1f;   // smoothed 0..1 level of each channel relative to the louder one

        // Reads the left/right peak levels from MusicBee and returns each as a 0..1 share of the louder channel.
        // MusicBee only exposes one combined spectrum, so the split shows the channel balance, not two separate spectra.
        public void ReadChannels(out float left, out float right)
        {
            left = 1f;
            right = 1f;
            try
            {
                if (api.NowPlaying_GetPeak == null) return;
                var peak = new float[2];
                if (!api.NowPlaying_GetPeak(peak, false)) return;

                var l = float.IsNaN(peak[0]) || float.IsInfinity(peak[0]) ? 0f : peak[0];
                var r = float.IsNaN(peak[1]) || float.IsInfinity(peak[1]) ? 0f : peak[1];
                if (l < 0f || r < 0f)
                {
                    // values given in dB: convert to linear amplitude
                    l = (float)Math.Pow(10.0, l / 20.0);
                    r = (float)Math.Pow(10.0, r / 20.0);
                }

                var loudest = Math.Max(l, r);
                if (loudest < 0.00001f) return;   // silence: keep both halves equal
                left = l / loudest;
                right = r / loudest;
            }
            catch (Exception ex)
            {
                PluginLog.Write("ReadChannels", ex);
            }
        }

        private void UpdateSpinAndChannels(float left, float right)
        {
            var now = Environment.TickCount;
            var seconds = Math.Max(0f, Math.Min(0.25f, (now - spinStamp) / 1000f));
            spinStamp = now;
            if (settings.RadialSpin)
            {
                var step = settings.RadialSpinSpeed * seconds * (float)(Math.PI / 180.0);
                spinAngle += settings.RadialSpinClockwise ? step : -step;
                var fullTurn = (float)(2.0 * Math.PI);
                if (spinAngle > fullTurn) spinAngle -= fullTurn;
                else if (spinAngle < -fullTurn) spinAngle += fullTurn;
            }

            chanLeft += (left - chanLeft) * (left > chanLeft ? 0.6f : 0.15f);
            chanRight += (right - chanRight) * (right > chanRight ? 0.6f : 0.15f);
        }

        private void UpdateSpectrumPlaybackFade()
        {
            var now = spectrumFadeClock.ElapsedTicks;
            var seconds = lastSpectrumFadeTicks == 0
                ? 0.0
                : Math.Max(0.0, Math.Min(0.25, (now - lastSpectrumFadeTicks) / (double)Stopwatch.Frequency));
            lastSpectrumFadeTicks = now;

            if (!settings.FadeSpectrumOnPlayPause)
            {
                spectrumPlaybackFade = 1f;
                return;
            }

            var target = playing ? 1f : 0f;
            if (settings.CdSpinUpMs <= 0)
            {
                spectrumPlaybackFade = target;
                return;
            }

            var k = 1.0 - Math.Exp(-3.0 * seconds / (settings.CdSpinUpMs / 1000.0));
            spectrumPlaybackFade += (float)((target - spectrumPlaybackFade) * k);
            if (Math.Abs(spectrumPlaybackFade - target) < 0.004f)
                spectrumPlaybackFade = target;
        }

        public void ApplyLevels(float[] values, string source, float rawMax, float left = 1f, float right = 1f)
        {
            UpdateSpinAndChannels(left, right);
            UpdateSpectrumPlaybackFade();
            if (settings.FadeSpectrumOnPlayPause && !playing) return;
            if (values == null) values = new float[64];

            lock (syncRoot)
            {
                if (currentSpectrum.Length != values.Length)
                {
                    currentSpectrum = new float[values.Length];
                }
                for (int i = 0; i < values.Length; i++)
                {
                    var current = float.IsNaN(values[i]) || float.IsInfinity(values[i]) ? 0f : Math.Abs(values[i]);
                    // fast attack (bars jump up with the beat), release follows the Smoothing setting
                    var factor = current > currentSpectrum[i] ? Math.Min(settings.Smoothing, 0.1f) : settings.Smoothing;
                    currentSpectrum[i] = currentSpectrum[i] * factor + current * (1f - factor);
                }
            }

        }

        private float[] GetSpectrumLevels()
        {
            if (api.NowPlaying_GetSpectrumData == null) return null;
            var values = new float[256];
            api.NowPlaying_GetSpectrumData(values);
            return HasSignal(values) ? NormalizeSpectrum(values) : null;
        }

        private float[] GetGraphLevels()
        {
            if (api.NowPlaying_GetSoundGraph == null) return null;
            var graph = new float[256];
            return api.NowPlaying_GetSoundGraph(graph) && HasSignal(graph) ? BuildLevelsFromGraph(graph) : null;
        }

        private float[] GetPeakLevels()
        {
            if (api.NowPlaying_GetPeak == null) return null;
            var peak = new float[2];
            return api.NowPlaying_GetPeak(peak, false) && HasSignal(peak) ? BuildLevelsFromPeak(peak) : null;
        }

        private static bool HasSignal(float[] values)
        {
            foreach (var value in values)
            {
                if (!float.IsNaN(value) && !float.IsInfinity(value) && Math.Abs(value) > 0.00001f)
                {
                    return true;
                }
            }

            return false;
        }

        private static float[] NormalizeSpectrum(float[] values)
        {
            var normalized = new float[values.Length];
            var hasDecibels = false;
            var maximum = 0f;

            foreach (var value in values)
            {
                if (!float.IsNaN(value) && !float.IsInfinity(value))
                {
                    hasDecibels |= value < 0f;
                    maximum = Math.Max(maximum, Math.Abs(value));
                }
            }

            for (int i = 0; i < values.Length; i++)
            {
                var value = values[i];
                if (float.IsNaN(value) || float.IsInfinity(value))
                {
                    continue;
                }

                normalized[i] = hasDecibels
                    ? Math.Max(0f, Math.Min(1f, (value + 72f) / 72f))
                    : maximum > 1f ? value / maximum : value;
            }

            return normalized;
        }

        private static float[] BuildLevelsFromGraph(float[] graph)
        {
            const int levelCount = 64;
            var levels = new float[levelCount];

            for (int i = 0; i < levelCount; i++)
            {
                var start = i * graph.Length / levelCount;
                var end = Math.Max(start + 1, (i + 1) * graph.Length / levelCount);
                var sum = 0f;
                for (int sample = start; sample < end; sample++)
                {
                    var value = graph[sample];
                    if (!float.IsNaN(value) && !float.IsInfinity(value))
                    {
                        sum += value * value;
                    }
                }

                levels[i] = (float)Math.Sqrt(sum / (end - start));
            }

            return levels;
        }

        private static float[] BuildLevelsFromPeak(float[] peak)
        {
            const int levelCount = 64;
            var levels = new float[levelCount];
            var left = peak.Length > 0 ? Math.Abs(peak[0]) : 0f;
            var right = peak.Length > 1 ? Math.Abs(peak[1]) : left;

            for (int i = 0; i < levelCount; i++)
            {
                var channelLevel = (i % 2 == 0) ? left : right;
                var shape = 0.35f + 0.65f * (float)Math.Abs(Math.Sin(i * 0.37));
                levels[i] = channelLevel * shape;
            }

            return levels;
        }

        // Used by the floating window: paints one frame into any Graphics (e.g. a per-pixel-alpha bitmap).
        // Only the radial ring gets (nearly invisible) pixels that catch clicks. Everything else stays transparent.
        private void FillClickableArea(Graphics g, Rectangle bounds, int alpha)
        {
            var inner = bounds;
            inner.Inflate(-8, -8);
            if (inner.Width <= 0 || inner.Height <= 0) return;

            if (inner.Width <= 4 || inner.Height <= 4) return;

            var oldMode = g.CompositingMode;
            g.CompositingMode = CompositingMode.SourceCopy;
            try
            {
                using (var brush = new SolidBrush(Color.FromArgb(alpha, 0, 0, 0)))
                {
                    var area = new RectangleF(inner.Left, inner.Top, inner.Width, inner.Height);
                    var outerRadius = Math.Min(area.Width, area.Height) / 2f;
                    var innerRadius = settings.GetRadialInnerRadius(outerRadius);
                    var fullLength = outerRadius - innerRadius;
                    var maxLength = fullLength * Math.Max(0.1f, Math.Min(1f, settings.BarLength / 100f));
                    var reachFrom = innerRadius;
                    var reachTo = innerRadius + maxLength;
                    var outer = reachTo + 2f;
                    var hole = reachFrom - 2f;
                    var cx = area.Left + area.Width / 2f;
                    var cy = area.Top + area.Height / 2f;
                    using (var path = new GraphicsPath(FillMode.Alternate))
                    {
                        path.AddEllipse(cx - outer, cy - outer, outer * 2f, outer * 2f);
                        if (hole > 2f) path.AddEllipse(cx - hole, cy - hole, hole * 2f, hole * 2f);
                        g.FillPath(brush, path);
                    }

                    if (settings.RotatingCdEnabled && rotatingCd.HasArtwork && PlaybackFade > 0.001f)
                    {
                        g.FillEllipse(brush, cx - innerRadius, cy - innerRadius, innerRadius * 2f, innerRadius * 2f);
                        var cdHoleRadius = rotatingCd.CoverVisible ? 0f : innerRadius * 0.13f;
                        if (cdHoleRadius > 0f)
                        {
                            using (var clear = new SolidBrush(Color.Transparent))
                            {
                                g.FillEllipse(clear, cx - cdHoleRadius, cy - cdHoleRadius, cdHoleRadius * 2f, cdHoleRadius * 2f);
                            }
                        }
                    }
                }
            }
            finally
            {
                g.CompositingMode = oldMode;
            }
        }

        public void PaintTo(Graphics g, Rectangle bounds, bool drawBars = true, bool drawCd = true)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var windowAlpha = Math.Max(51, Math.Min(255, (int)Math.Round(settings.FloatingOpacity * 2.55)));
            var clickAlpha = Math.Max(1, (int)Math.Ceiling(128.0 / windowAlpha));
            g.Clear(Color.Transparent);
            if (settings.ClickThroughBackground)
            {
                FillClickableArea(g, bounds, clickAlpha);
            }
            else
            {
                g.Clear(Color.FromArgb(clickAlpha, 0, 0, 0));
            }

            if (drawBars || drawCd)
                DrawSpectrum(g, SnapshotSpectrum(), bounds, drawBars, drawCd);
        }

        public void ClearGpuCdCenter(Graphics g, Rectangle bounds)
        {
            var inner = bounds;
            inner.Inflate(-8, -8);
            if (inner.Width <= 4 || inner.Height <= 4 || !rotatingCd.HasArtwork) return;
            var outerRadius = Math.Min(inner.Width, inner.Height) / 2f;
            var innerRadius = settings.GetRadialInnerRadius(outerRadius);
            rotatingCd.ClearGpuCenter(g, inner.Left + inner.Width / 2f, inner.Top + inner.Height / 2f,
                innerRadius * 2f, settings, PlaybackFade);
        }

        private D2D.Factory direct2DFactory;
        private D2D.DeviceContextRenderTarget direct2DTarget;
        private D2D.SolidColorBrush direct2DBrush;
        private bool direct2DFailed;
        private readonly D2D.PathGeometry[] gpuGeometryBatches = new D2D.PathGeometry[256];
        private readonly D2D.GeometrySink[] gpuGeometrySinks = new D2D.GeometrySink[256];
        private readonly Color[] gpuBatchColors = new Color[256];

        public bool CanUseGpu { get { return !direct2DFailed; } }

        public void ResetGpuFailure()
        {
            direct2DFailed = false;
        }

        public void ResetGpuTarget()
        {
            DisposeDirect2D();
            direct2DFailed = false;
        }

        public bool DrawFrameDirect2D(IntPtr dc, Rectangle bounds)
        {
            if (direct2DFailed) return false;
            try
            {
                EnsureDirect2DTarget();
                direct2DTarget.BindDeviceContext(dc, new D2DRaw.RawRectangle(0, 0, bounds.Width, bounds.Height));
                direct2DTarget.AntialiasMode = D2D.AntialiasMode.PerPrimitive;
                direct2DTarget.BeginDraw();
                DrawRadialBarsDirect2D(bounds);
                direct2DTarget.EndDraw();
                return true;
            }
            catch (Exception ex)
            {
                direct2DFailed = true;
                PluginLog.Write("Direct2D GPU rendering; using CPU fallback", ex);
                DisposeDirect2D();
                return false;
            }
        }

        private void EnsureDirect2DTarget()
        {
            if (direct2DTarget != null) return;

            direct2DFactory = new D2D.Factory(D2D.FactoryType.SingleThreaded);
            var properties = new D2D.RenderTargetProperties(
                D2D.RenderTargetType.Hardware,
                new D2D.PixelFormat(D2DX.Format.B8G8R8A8_UNorm, D2D.AlphaMode.Premultiplied),
                96f, 96f, D2D.RenderTargetUsage.GdiCompatible, D2D.FeatureLevel.Level_DEFAULT);
            direct2DTarget = new D2D.DeviceContextRenderTarget(direct2DFactory, properties);
            direct2DBrush = new D2D.SolidColorBrush(direct2DTarget,
                new D2DRaw.RawColor4(1f, 1f, 1f, 1f));
        }

        private void DrawRadialBarsDirect2D(Rectangle bounds)
        {
            var inner = bounds;
            inner.Inflate(-8, -8);
            if (inner.Width <= 4 || inner.Height <= 4) return;
            var area = new RectangleF(inner.Left, inner.Top, inner.Width, inner.Height);
            var cx = area.Left + area.Width / 2f;
            var cy = area.Top + area.Height / 2f;
            var outerRadius = Math.Min(area.Width, area.Height) / 2f;
            var innerRadius = settings.GetRadialInnerRadius(outerRadius);
            var maxLength = (outerRadius - innerRadius) * Math.Max(0.1f, Math.Min(1f, settings.BarLength / 100f));
            if (maxLength < 2f)
            {
                rotatingCd.DrawDirect2D(direct2DTarget, direct2DFactory, cx, cy, innerRadius * 2f, settings, PlaybackFade);
                return;
            }
            if (settings.FadeSpectrumOnPlayPause && spectrumPlaybackFade <= 0.001f)
            {
                rotatingCd.DrawDirect2D(direct2DTarget, direct2DFactory, cx, cy, innerRadius * 2f, settings, PlaybackFade);
                return;
            }

            var spectrum = SnapshotSpectrum();
            var hasData = spectrum != null && spectrum.Length > 0 && HasSignal(spectrum);
            var totalBars = Math.Max(8, Math.Min(240, settings.RadialBarCount));
            if (totalBars % 2 == 1) totalBars++;
            var halfBars = totalBars / 2;
            var bands = bandScratch;
            if (hasData)
            {
                var strongest = 0f;
                for (var b = 0; b < halfBars; b++)
                {
                    bands[b] = SampleBand(spectrum, b, halfBars) * (1f + 1.8f * (b + 0.5f) / halfBars);
                    if (bands[b] > strongest) strongest = bands[b];
                }
                if (float.IsNaN(strongest) || float.IsInfinity(strongest)) strongest = 0f;
                radialPeak = Math.Max(radialPeak * 0.992f, strongest);
                if (float.IsNaN(radialPeak) || float.IsInfinity(radialPeak)) radialPeak = 0.001f;
                var gain = 1f / Math.Max(radialPeak, 0.0005f);
                for (var b = 0; b < halfBars; b++) bands[b] *= gain;
            }

            var halfGap = Math.Max(0, settings.BarSpacing) / 2.0;
            var colors = GetSpectrumColors();
            var look = settings.RadialLook;
            var segmentCount = Math.Max(2, Math.Min(40, look.Segments));
            const int smoothColorBuckets = 256;
            var batchCount = look.Segmented ? segmentCount : smoothColorBuckets;
            try
            {
                for (var i = 0; i < totalBars; i++)
                {
                    var p = (i + 0.5f) / totalBars;
                    var band = i < halfBars ? i : totalBars - 1 - i;
                    if (!settings.RadialLinkChannels && i < halfBars) band = halfBars - 1 - i;
                    if (settings.CenteredFrequencyRange) band = halfBars - 1 - band;
                    float level = 0.12f;
                    if (hasData)
                    {
                        var raw = bands[band] * settings.Sensitivity;
                        if (!settings.RadialLinkChannels) raw *= i < halfBars ? chanRight : chanLeft;
                        var value = float.IsNaN(raw) || float.IsInfinity(raw) ? 0f : Math.Max(0f, Math.Min(1f, raw));
                        level = (float)(Math.Log10(1 + value * 40) / Math.Log10(41));
                    }
                    if (settings.FadeSpectrumOnPlayPause) level *= spectrumPlaybackFade;

                    var angle = 2.0 * Math.PI * p + spinAngle;
                    var halfStep = Math.PI / totalBars;
                    if (!look.Segmented)
                    {
                        var length = Math.Max(4f * PlaybackFade, maxLength * level);
                        var bucket = (int)Math.Round(level * (batchCount - 1));
                        var color = MultiplyAlpha(
                            LerpColor(colors.Item2, colors.Item1, (float)bucket / (batchCount - 1)), PlaybackFade);
                        AddWedgeDirect2D(bucket, cx, cy, angle, halfStep, halfGap, innerRadius, innerRadius + length,
                            color, gpuGeometryBatches, gpuGeometrySinks, gpuBatchColors);
                        continue;
                    }

                    var gap = Math.Max(0, Math.Min(10, look.SegmentGap));
                    var pieceLength = Math.Max(1f, (maxLength - (segmentCount - 1) * gap) / segmentCount);
                    var lit = Math.Max(1, Math.Min(segmentCount, (int)Math.Round(level * segmentCount)));
                    for (var k = 0; k < lit; k++)
                    {
                        var pieceStart = innerRadius + k * (pieceLength + gap);
                        var color = MultiplyAlpha(
                            LerpColor(colors.Item2, colors.Item1, (k + 1f) / segmentCount), PlaybackFade);
                        AddWedgeDirect2D(k, cx, cy, angle, halfStep, halfGap, pieceStart, pieceStart + pieceLength,
                            color, gpuGeometryBatches, gpuGeometrySinks, gpuBatchColors);
                    }
                }

                for (var i = 0; i < batchCount; i++)
                {
                    if (gpuGeometrySinks[i] == null) continue;
                    gpuGeometrySinks[i].Close();
                    gpuGeometrySinks[i].Dispose();
                    gpuGeometrySinks[i] = null;
                    var color = gpuBatchColors[i];
                    direct2DBrush.Color = new D2DRaw.RawColor4(
                        color.R / 255f, color.G / 255f, color.B / 255f, color.A / 255f);
                    direct2DTarget.FillGeometry(gpuGeometryBatches[i], direct2DBrush);
                }
            }
            finally
            {
                for (var i = 0; i < batchCount; i++)
                {
                    if (gpuGeometrySinks[i] != null) gpuGeometrySinks[i].Dispose();
                    if (gpuGeometryBatches[i] != null) gpuGeometryBatches[i].Dispose();
                    gpuGeometrySinks[i] = null;
                    gpuGeometryBatches[i] = null;
                    gpuBatchColors[i] = Color.Empty;
                }
            }
            rotatingCd.DrawDirect2D(direct2DTarget, direct2DFactory, cx, cy, innerRadius * 2f, settings, PlaybackFade);
        }

        private void AddWedgeDirect2D(int batch, float cx, float cy, double angle, double halfStep, double halfGap,
            double radiusFrom, double radiusTo, Color color, D2D.PathGeometry[] geometries,
            D2D.GeometrySink[] sinks, Color[] batchColors)
        {
            var pointCount = GetWedgePoints(
                cx, cy, angle, halfStep, halfGap, radiusFrom, radiusTo, out var points);
            if (pointCount == 0) return;

            if (sinks[batch] == null)
            {
                geometries[batch] = new D2D.PathGeometry(direct2DFactory);
                sinks[batch] = geometries[batch].Open();
                batchColors[batch] = color;
            }

            var sink = sinks[batch];
            sink.BeginFigure(new D2DRaw.RawVector2(points[0].X, points[0].Y),
                D2D.FigureBegin.Filled);
            for (var i = 1; i < pointCount; i++)
                sink.AddLine(new D2DRaw.RawVector2(points[i].X, points[i].Y));
            sink.EndFigure(D2D.FigureEnd.Closed);
        }

        private void DisposeDirect2D()
        {
            if (direct2DBrush != null) direct2DBrush.Dispose();
            rotatingCd.ResetDirect2DResources();
            if (direct2DTarget != null) direct2DTarget.Dispose();
            if (direct2DFactory != null) direct2DFactory.Dispose();
            direct2DBrush = null;
            direct2DTarget = null;
            direct2DFactory = null;
        }

        private float[] SnapshotSpectrum()
        {
            lock (syncRoot)
            {
                if (currentSpectrum == null)
                {
                    return null;
                }

                return (float[])currentSpectrum.Clone();
            }
        }

        private void DrawSpectrum(Graphics g, float[] spectrum, Rectangle bounds, bool drawBars, bool drawCd)
        {
            var inner = bounds;
            inner.Inflate(-8, -8);
            if (inner.Width <= 0 || inner.Height <= 0)
            {
                return;
            }

            DrawRadialSpectrum(g, spectrum, inner, drawBars, drawCd);
        }

        // Radial bars are spread evenly around a ring and follow log-spaced frequency bands.
        private float radialPeak = 0.001f;
        private readonly float[] bandScratch = new float[120];
        private readonly PointF[][] wedgePointScratch = new PointF[68][];
        private float[] radialBandEdges;
        private int cachedBandCount;
        private int cachedMaxBin;

        private float PlaybackFade
        {
            get { return settings.FadeSpectrumOnPlayPause ? spectrumPlaybackFade : 1f; }
        }

        private float SampleBand(float[] s, int band, int bandCount)
        {
            var maxBin = Math.Min(s.Length - 1, 190);
            if (maxBin < 2) return s.Length > 0 ? Math.Abs(s[0]) : 0f;

            if (radialBandEdges == null || cachedBandCount != bandCount || cachedMaxBin != maxBin)
            {
                const float minBin = 0.8f;
                var ratio = maxBin / minBin;
                radialBandEdges = new float[bandCount + 1];
                for (var i = 0; i <= bandCount; i++)
                    radialBandEdges[i] = minBin * (float)Math.Pow(ratio, (float)i / bandCount);
                cachedBandCount = bandCount;
                cachedMaxBin = maxBin;
            }

            var lo = radialBandEdges[band];
            var hi = radialBandEdges[band + 1];
            var first = (int)Math.Floor(lo);
            var last = Math.Min(maxBin, (int)Math.Ceiling(hi));

            if (last - first < 1)
            {
                // narrow (bass) band: interpolate between neighbouring bins so neighbouring bars differ smoothly
                var center = (lo + hi) * 0.5f;
                var index = Math.Min(maxBin - 1, (int)center);
                var frac = center - index;
                return Math.Abs(s[index]) * (1f - frac) + Math.Abs(s[index + 1]) * frac;
            }

            var peak = 0f;
            for (var i = first; i <= last; i++)
            {
                peak = Math.Max(peak, Math.Abs(s[i]));
            }
            return peak;
        }

        private void DrawRadialSpectrum(Graphics g, float[] spectrum, Rectangle inner, bool drawBars, bool drawCd)
        {
            if (!drawBars && !drawCd) return;
            var area = new RectangleF(inner.Left, inner.Top, inner.Width, inner.Height);
            if (area.Width <= 4f || area.Height <= 4f) return;

            var cx = area.Left + area.Width / 2f;
            var cy = area.Top + area.Height / 2f;
            var outerRadius = Math.Min(area.Width, area.Height) / 2f;
            var innerRadius = settings.GetRadialInnerRadius(outerRadius);
            var fullLength = outerRadius - innerRadius;
            var maxLength = fullLength * Math.Max(0.1f, Math.Min(1f, settings.BarLength / 100f));   // "Bar length" setting
            if (maxLength < 2f)
            {
                if (drawCd) rotatingCd.Draw(g, cx, cy, innerRadius * 2f, settings, PlaybackFade);
                return;
            }
            if (settings.FadeSpectrumOnPlayPause && spectrumPlaybackFade <= 0.001f)
            {
                if (drawCd) rotatingCd.Draw(g, cx, cy, innerRadius * 2f, settings, PlaybackFade);
                return;
            }

            var hasData = spectrum != null && spectrum.Length > 0 && HasSignal(spectrum);
            var totalBars = Math.Max(8, Math.Min(240, settings.RadialBarCount));
            if (totalBars % 2 == 1) totalBars++;
            var halfBars = totalBars / 2;

            // One level per frequency band, mirrored across both halves of the radial ring.
            var bands = bandScratch;
            if (hasData)
            {
                var strongest = 0f;
                for (int b = 0; b < halfBars; b++)
                {
                    var level = SampleBand(spectrum, b, halfBars)
                        * (1f + 1.8f * (b + 0.5f) / halfBars);   // treble tilt
                    bands[b] = level;
                    if (level > strongest) strongest = level;
                }

                // Automatic gain: loudest band ~ full length, adapting between loud and quiet passages.
                if (float.IsNaN(strongest) || float.IsInfinity(strongest)) strongest = 0f;
                radialPeak = Math.Max(radialPeak * 0.992f, strongest);
                if (float.IsNaN(radialPeak) || float.IsInfinity(radialPeak)) radialPeak = 0.001f;
                var gain = 1f / Math.Max(radialPeak, 0.0005f);   // adapts to whatever scale MusicBee reports
                for (int b = 0; b < halfBars; b++) bands[b] *= gain;
            }

            if (drawBars && (!settings.FadeSpectrumOnPlayPause || spectrumPlaybackFade > 0.001f))
            {
                var colors = GetSpectrumColors();
                using (var wedgeBrush = new SolidBrush(Color.White))
                {
                    for (int i = 0; i < totalBars; i++)
                    {
                        var p = (i + 0.5f) / totalBars;
                        var band = i < halfBars ? i : totalBars - 1 - i;
                        if (!settings.RadialLinkChannels && i < halfBars) band = halfBars - 1 - i;
                        if (settings.CenteredFrequencyRange) band = halfBars - 1 - band;

                        float level;
                        if (hasData)
                        {
                            var raw = bands[band] * settings.Sensitivity;
                            if (!settings.RadialLinkChannels) raw *= i < halfBars ? chanRight : chanLeft;
                            var value = float.IsNaN(raw) || float.IsInfinity(raw) ? 0f : Math.Max(0f, Math.Min(1f, raw));
                            level = (float)(Math.Log10(1 + value * 40) / Math.Log10(41));
                        }
                        else
                        {
                            level = 0.12f;   // silence / nothing playing: a visible ring of short bars
                        }
                        if (settings.FadeSpectrumOnPlayPause) level *= spectrumPlaybackFade;

                        DrawWedgeBar(g, wedgeBrush, cx, cy, 2.0 * Math.PI * p + spinAngle, Math.PI / totalBars,
                            innerRadius, maxLength, level, colors.Item1, colors.Item2, PlaybackFade);
                    }
                }
            }

            if (drawCd) rotatingCd.Draw(g, cx, cy, innerRadius * 2f, settings, PlaybackFade);
        }

        private static bool PieceLit(int index, int lit)
        {
            return index < lit;
        }

        private static Color LerpColor(Color a, Color b, float t)
        {
            t = Math.Max(0f, Math.Min(1f, t));
            return Color.FromArgb(
                (int)(a.A + (b.A - a.A) * t),
                (int)(a.R + (b.R - a.R) * t),
                (int)(a.G + (b.G - a.G) * t),
                (int)(a.B + (b.B - a.B) * t));
        }

        private static Color MultiplyAlpha(Color color, float opacity)
        {
            return Color.FromArgb(
                (int)Math.Round(color.A * Math.Max(0f, Math.Min(1f, opacity))),
                color.R, color.G, color.B);
        }

        // One bar of the radial look: a single wedge, or stacked pieces (like an LED meter).
        private void DrawWedgeBar(Graphics g, SolidBrush brush, float cx, float cy, double angle, double halfStep,
            float innerRadius, float maxLength, float level, Color tip, Color baseColor, float playbackFade)
        {
            var look = settings.RadialLook;
            var halfGap = Math.Max(0, settings.BarSpacing) / 2.0;
            if (!look.Segmented)
            {
                var length = Math.Max(4f * playbackFade, maxLength * level);
                var startRadius = innerRadius;
                var endRadius = innerRadius + length;
                brush.Color = MultiplyAlpha(LerpColor(baseColor, tip, level), playbackFade);
                FillWedge(g, brush, cx, cy, angle, halfStep, halfGap, startRadius, endRadius);
                return;
            }

            var count = Math.Max(2, Math.Min(40, look.Segments));
            var gap = Math.Max(0, Math.Min(10, look.SegmentGap));
            var pieceLength = Math.Max(1f, (maxLength - (count - 1) * gap) / count);
            var lit = Math.Max(1, Math.Min(count, (int)Math.Round(level * count)));
            var start = innerRadius;
            for (var k = 0; k < count; k++)
            {
                if (!PieceLit(k, lit)) continue;

                var pieceStart = start + k * (pieceLength + gap);
                brush.Color = MultiplyAlpha(LerpColor(baseColor, tip, (k + 1f) / count), playbackFade);
                FillWedge(g, brush, cx, cy, angle, halfStep, halfGap, pieceStart, pieceStart + pieceLength);
            }
        }

        private static PointF WedgeCorner(float cx, float cy, double angle, double along, double sideways)
        {
            // along = distance on the radial boundary line, sideways = offset towards the inside of the bar
            return new PointF(
                (float)(cx + along * Math.Sin(angle) + sideways * Math.Cos(angle)),
                (float)(cy - along * Math.Cos(angle) + sideways * Math.Sin(angle)));
        }

        private static double NormalizeAngle(double a)
        {
            while (a > Math.PI) a -= 2.0 * Math.PI;
            while (a < -Math.PI) a += 2.0 * Math.PI;
            return a;
        }

        // A ring segment whose two sides are parallel to the radial lines between the bars, moved inwards by half the gap:
        // the gap between neighbouring bars is equally wide everywhere, the bar itself gets wider towards the outside.
        private void FillWedge(Graphics g, Brush brush, float cx, float cy, double angle, double halfStep,
            double halfGap, double radiusFrom, double radiusTo)
        {
            var count = GetWedgePoints(cx, cy, angle, halfStep, halfGap, radiusFrom, radiusTo, out var points);
            if (count > 0) g.FillPolygon(brush, points);
        }

        private int GetWedgePoints(float cx, float cy, double angle, double halfStep,
            double halfGap, double radiusFrom, double radiusTo, out PointF[] points)
        {
            points = null;
            if (radiusTo <= radiusFrom) return 0;
            var minAlong = halfGap / Math.Tan(halfStep);   // closer to the center the two sides would cross
            var along1 = Math.Max(minAlong, Math.Sqrt(Math.Max(0.0, radiusFrom * radiusFrom - halfGap * halfGap)));
            var along2 = Math.Max(minAlong, Math.Sqrt(Math.Max(0.0, radiusTo * radiusTo - halfGap * halfGap)));
            if (along2 <= along1 + 0.1) return 0;
            var radius1 = Math.Sqrt(along1 * along1 + halfGap * halfGap);
            var radius2 = Math.Sqrt(along2 * along2 + halfGap * halfGap);

            var leftAngle = angle - halfStep;
            var rightAngle = angle + halfStep;
            var left1 = WedgeCorner(cx, cy, leftAngle, along1, halfGap);
            var left2 = WedgeCorner(cx, cy, leftAngle, along2, halfGap);
            var right2 = WedgeCorner(cx, cy, rightAngle, along2, -halfGap);
            var right1 = WedgeCorner(cx, cy, rightAngle, along1, -halfGap);

            var outerStart = Math.Atan2(left2.Y - cy, left2.X - cx);
            var outerSweep = NormalizeAngle(Math.Atan2(right2.Y - cy, right2.X - cx) - outerStart);
            var innerStart = Math.Atan2(right1.Y - cy, right1.X - cx);
            var innerSweep = NormalizeAngle(Math.Atan2(left1.Y - cy, left1.X - cx) - innerStart);
            var outerSteps = Math.Max(1, Math.Min(32, (int)Math.Ceiling(Math.Abs(outerSweep) * radius2 / 6.0)));
            var innerSteps = Math.Max(1, Math.Min(32, (int)Math.Ceiling(Math.Abs(innerSweep) * radius1 / 6.0)));

            var pointCount = outerSteps + innerSteps + 3;
            points = wedgePointScratch[pointCount];
            if (points == null)
                wedgePointScratch[pointCount] = points = new PointF[pointCount];
            var n = 0;
            points[n++] = left1;
            for (var j = 0; j <= outerSteps; j++)
            {
                var a = outerStart + outerSweep * j / outerSteps;
                points[n++] = new PointF((float)(cx + radius2 * Math.Cos(a)), (float)(cy + radius2 * Math.Sin(a)));
            }

            for (var j = 0; j <= innerSteps; j++)
            {
                var a = innerStart + innerSweep * j / innerSteps;
                points[n++] = new PointF((float)(cx + radius1 * Math.Cos(a)), (float)(cy + radius1 * Math.Sin(a)));
            }

            return n;
        }

        private Color ApplyBarOpacity(Color color)
        {
            if (settings.BarOpacity >= 100) return color;
            return Color.FromArgb((int)Math.Round(color.A * Math.Max(10, settings.BarOpacity) / 100.0), color);
        }

        private Tuple<Color, Color> GetSpectrumColors()
        {
            return Tuple.Create(
                ApplyBarOpacity(settings.CustomTopColor),
                ApplyBarOpacity(settings.CustomBottomColor));
        }
    }

    // Borderless, title-bar-less window with a per-pixel-alpha (truly transparent) background.
    // Drag anywhere to move it, drag the edges to resize, right-click for the settings menu.
    internal sealed class SpectrumFloatingWindow : Form
    {
        private const int WS_EX_LAYERED = 0x00080000;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_TOPMOST = 0x00000008;
        private const int GWL_EXSTYLE = -20;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOACTIVATE = 0x0010;
        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        private static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);
        private static readonly IntPtr HWND_BOTTOM = new IntPtr(1);
        private const int WM_NCHITTEST = 0x0084;
        private const int WM_MOUSEWHEEL = 0x020A;
        private const int WM_NCLBUTTONDBLCLK = 0x00A3;
        private const int WM_NCRBUTTONDOWN = 0x00A4;
        private const int WM_RBUTTONUP = 0x0205;
        private const int WM_NCRBUTTONUP = 0x00A5;
        private const int ULW_ALPHA = 0x00000002;
        private const int ResizeGrip = 8;

        private readonly SpectrumSettings settings;
        private readonly SpectrumRenderer renderer;
        private readonly Action openSettings;
        private readonly Action saveSettings;
        private Bitmap frame;
        private IntPtr frameDc;
        private IntPtr frameBitmap;
        private IntPtr previousFrameBitmap;
        private IntPtr frameBits;
        private readonly System.Windows.Forms.Timer wheelSaveTimer;
        private readonly System.Windows.Forms.Timer layerTimer;   // layer 2: watches whether MusicBee is the active program
        private bool? musicBeeWasActive;
        private readonly uint ownProcessId = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;

        public SpectrumFloatingWindow(Plugin.MusicBeeApiInterface api, SpectrumSettings settings,
            Action openSettings, Action saveSettings)
        {
            this.settings = settings;
            this.openSettings = openSettings;
            this.saveSettings = saveSettings;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            MinimumSize = new Size(SpectrumSettings.FloatingMinSize, SpectrumSettings.FloatingMinSize);
            MaximumSize = new Size(SpectrumSettings.FloatingMaxSize, SpectrumSettings.FloatingMaxSize);
            TopMost = settings.FloatingLayer == 0;

            // Never added to a parent: only used to read spectrum data and to paint into our bitmap.
            renderer = new SpectrumRenderer(api);
            renderer.SetSettings(settings);

            // the wheel changes the size many times in a row: write the settings file once, shortly after the last notch
            wheelSaveTimer = new System.Windows.Forms.Timer { Interval = 500 };
            wheelSaveTimer.Tick += (_, __) =>
            {
                wheelSaveTimer.Stop();
                StoreBounds();
                saveSettings();
            };

            layerTimer = new System.Windows.Forms.Timer { Interval = 250 };
            layerTimer.Tick += (_, __) => CheckActiveProgram();

            ApplyPlacement(false);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= WS_EX_LAYERED | WS_EX_TOOLWINDOW;   // layered + hidden from Alt-Tab
                return cp;
            }
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        public void ApplySettings()
        {
            renderer.ResetGpuFailure();
            ApplyLayer();
            Render();
        }

        public void SetArtwork(string base64)
        {
            RunOnWindowThread(() => renderer.SetArtwork(base64));
        }

        public void SetPlaying(bool playing)
        {
            RunOnWindowThread(() => renderer.SetPlaying(playing));
        }

        public void OnCdTrackChanged()
        {
            RunOnWindowThread(renderer.OnTrackChanged);
        }

        private void RunOnWindowThread(Action update)
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (InvokeRequired)
            {
                try
                {
                    BeginInvoke(new Action(() => RunOnWindowThread(update)));
                }
                catch (InvalidOperationException ex)
                {
                    PluginLog.Write("CD window update", ex);
                }
                return;
            }

            try
            {
                update();
                Render();
            }
            catch (Exception ex)
            {
                PluginLog.Write("CD window update", ex);
            }
        }

        public void ResetPlacement()
        {
            ApplyPlacement(true);
            Render();
        }

        // Used by the settings window: new width, the height follows with the same aspect ratio, kept around the center.
        public void SetWidthKeepAspect(int width)
        {
            width = Math.Max(SpectrumSettings.FloatingMinSize, Math.Min(SpectrumSettings.FloatingMaxSize, width));
            var height = (int)Math.Round(Height * (double)width / Math.Max(1, Width));
            height = Math.Max(SpectrumSettings.FloatingMinSize, Math.Min(SpectrumSettings.FloatingMaxSize, height));
            if (width == Width && height == Height) return;

            var centerX = Left + Width / 2;
            var centerY = Top + Height / 2;
            SetBounds(centerX - width / 2, centerY - height / 2, width, height);

            wheelSaveTimer.Stop();
            wheelSaveTimer.Start();   // positions/size are stored and saved shortly after
        }

        public void RefreshFrame(float[] levels, string source, float rawMax, float left = 1f, float right = 1f)
        {
            if (IsDisposed || !IsHandleCreated || !Visible) return;
            try
            {
                renderer.ApplyLevels(levels, source, rawMax, left, right);
                Render();
            }
            catch (Exception ex)
            {
                PluginLog.Write("floating frame", ex);
            }
        }

        private void ApplyPlacement(bool useDefault)
        {
            var width = Math.Max(SpectrumSettings.FloatingMinSize, Math.Min(SpectrumSettings.FloatingMaxSize, settings.FloatingWidth));
            var height = Math.Max(SpectrumSettings.FloatingMinSize, Math.Min(SpectrumSettings.FloatingMaxSize, settings.FloatingHeight));
            var bounds = new Rectangle(settings.FloatingX, settings.FloatingY, width, height);

            var onScreen = false;
            if (!useDefault && settings.FloatingX != int.MinValue && settings.FloatingY != int.MinValue)
            {
                foreach (var screen in Screen.AllScreens)
                {
                    if (screen.WorkingArea.IntersectsWith(bounds)) onScreen = true;
                }
            }

            if (!onScreen)
            {
                var area = Screen.PrimaryScreen.WorkingArea;
                bounds = new Rectangle(area.Left + (area.Width - width) / 2, area.Top + (area.Height - height) / 2, width, height);
            }

            Bounds = bounds;
        }

        private void Render()
        {
            if (IsDisposed || !IsHandleCreated) return;
            var size = Size;
            if (size.Width <= 0 || size.Height <= 0) return;

            EnsureFrame(size);

            var useGpu = settings.GpuAcceleration && renderer.CanUseGpu;
            using (var g = Graphics.FromImage(frame))
            {
                renderer.PaintTo(g, new Rectangle(Point.Empty, size), !useGpu, !useGpu);
            }

            if (useGpu && !PushBitmap(true))
            {
                using (var g = Graphics.FromImage(frame))
                {
                    renderer.PaintTo(g, new Rectangle(Point.Empty, size));
                }
                PushBitmap(false);
            }
            else if (!useGpu)
            {
                PushBitmap(false);
            }
        }

        private void EnsureFrame(Size size)
        {
            if (frame != null && frame.Width == size.Width && frame.Height == size.Height) return;
            renderer.ResetGpuTarget();
            ReleaseFrame();

            var screenDc = GetDC(IntPtr.Zero);
            try
            {
                if (screenDc == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                frameDc = CreateCompatibleDC(screenDc);
                if (frameDc == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());

                var info = new NativeBitmapInfo
                {
                    Header = new NativeBitmapInfoHeader
                    {
                        Size = (uint)Marshal.SizeOf(typeof(NativeBitmapInfoHeader)),
                        Width = size.Width,
                        Height = -size.Height,
                        Planes = 1,
                        BitCount = 32,
                        Compression = 0
                    }
                };
                frameBitmap = CreateDIBSection(screenDc, ref info, 0, out frameBits, IntPtr.Zero, 0);
                if (frameBitmap == IntPtr.Zero || frameBits == IntPtr.Zero)
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());

                previousFrameBitmap = SelectObject(frameDc, frameBitmap);
                if (previousFrameBitmap == IntPtr.Zero || previousFrameBitmap == new IntPtr(-1))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());

                frame = new Bitmap(size.Width, size.Height, size.Width * 4, PixelFormat.Format32bppPArgb, frameBits);
            }
            catch
            {
                ReleaseFrame();
                throw;
            }
            finally
            {
                ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        private void ReleaseFrame()
        {
            if (frame != null) frame.Dispose();
            frame = null;
            if (frameDc != IntPtr.Zero && previousFrameBitmap != IntPtr.Zero && previousFrameBitmap != new IntPtr(-1))
                SelectObject(frameDc, previousFrameBitmap);
            previousFrameBitmap = IntPtr.Zero;
            frameBits = IntPtr.Zero;
            if (frameBitmap != IntPtr.Zero) DeleteObject(frameBitmap);
            frameBitmap = IntPtr.Zero;
            if (frameDc != IntPtr.Zero) DeleteDC(frameDc);
            frameDc = IntPtr.Zero;
        }

        private bool PushBitmap(bool drawGpu)
        {
            var screenDc = GetDC(IntPtr.Zero);
            try
            {
                if (screenDc == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                if (drawGpu && !renderer.DrawFrameDirect2D(frameDc, new Rectangle(0, 0, frame.Width, frame.Height)))
                {
                    return false;
                }
                if (drawGpu)
                {
                    using (var g = Graphics.FromImage(frame))
                        renderer.ClearGpuCdCenter(g, new Rectangle(0, 0, frame.Width, frame.Height));
                }

                var size = new NativeSize { cx = frame.Width, cy = frame.Height };
                var source = new NativePoint { x = 0, y = 0 };
                var destination = new NativePoint { x = Left, y = Top };
                var windowAlpha = (byte)Math.Max(51, Math.Min(255, (int)Math.Round(settings.FloatingOpacity * 2.55)));
                var blend = new BlendFunction { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = windowAlpha, AlphaFormat = 1 };
                if (!UpdateLayeredWindow(Handle, screenDc, ref destination, ref size, frameDc, ref source, 0, ref blend, ULW_ALPHA))
                {
                    PluginLog.Info("UpdateLayeredWindow failed, error " + Marshal.GetLastWin32Error());
                }
                return true;
            }
            finally
            {
                ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ApplyLayer();
            Render();
        }

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            if (settings.FloatingLayer == 1) SetLayer(HWND_BOTTOM);   // desktop only: never stay above other windows
        }

        private void SetLayer(IntPtr insertAfter)
        {
            if (!IsHandleCreated) return;
            SetWindowPos(Handle, insertAfter, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }

        // 0 = always on top, 1 = only on the desktop (behind other windows), 2 = on top only while MusicBee is the active program
        private void ApplyLayer()
        {
            musicBeeWasActive = null;
            if (!IsHandleCreated)
            {
                TopMost = settings.FloatingLayer == 0;
                return;
            }

            layerTimer.Enabled = settings.FloatingLayer == 2;
            switch (settings.FloatingLayer)
            {
                case 0:
                    SetLayer(HWND_TOPMOST);
                    break;
                case 1:
                    SetLayer(HWND_NOTOPMOST);
                    SetLayer(HWND_BOTTOM);
                    break;
                default:
                    CheckActiveProgram();
                    break;
            }
        }

        private void CheckActiveProgram()
        {
            if (IsDisposed || !IsHandleCreated || settings.FloatingLayer != 2) return;

            var foreground = GetForegroundWindow();
            uint processId;
            GetWindowThreadProcessId(foreground, out processId);
            var mine = foreground != IntPtr.Zero && processId == ownProcessId;
            if (musicBeeWasActive.HasValue && musicBeeWasActive.Value == mine) return;
            musicBeeWasActive = mine;

            if (mine)
            {
                SetLayer(HWND_TOPMOST);
                return;
            }

            // another program is active: leave the top layer and sit directly behind that program's window
            SetLayer(HWND_NOTOPMOST);
            if (foreground == IntPtr.Zero) return;
            if ((GetWindowLong(foreground, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0) return;
            var className = new System.Text.StringBuilder(64);
            GetClassName(foreground, className, className.Capacity);
            var name = className.ToString();
            if (name == "Progman" || name == "WorkerW" || name == "Shell_TrayWnd") return;   // desktop / taskbar: stay where we are
            SetLayer(foreground);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            Render();
        }

        protected override void OnResizeEnd(EventArgs e)
        {
            base.OnResizeEnd(e);
            StoreBounds();
            saveSettings();
        }

        private void StoreBounds()
        {
            settings.FloatingX = Left;
            settings.FloatingY = Top;
            settings.FloatingWidth = Width;
            settings.FloatingHeight = Height;
        }

        // Mouse wheel over the window: scale it around its center, 10 % per notch, between the
        // minimum size and 3x the default size. The aspect ratio is kept.
        private void ResizeByWheel(int wheelDelta)
        {
            if (wheelDelta == 0 || Width <= 0 || Height <= 0) return;

            var factor = Math.Pow(1.1, wheelDelta / 120.0);
            var minFactor = Math.Max((double)SpectrumSettings.FloatingMinSize / Width, (double)SpectrumSettings.FloatingMinSize / Height);
            var maxFactor = Math.Min((double)SpectrumSettings.FloatingMaxSize / Width, (double)SpectrumSettings.FloatingMaxSize / Height);
            factor = Math.Max(minFactor, Math.Min(maxFactor, factor));

            var newWidth = Math.Max(SpectrumSettings.FloatingMinSize, Math.Min(SpectrumSettings.FloatingMaxSize, (int)Math.Round(Width * factor)));
            var newHeight = Math.Max(SpectrumSettings.FloatingMinSize, Math.Min(SpectrumSettings.FloatingMaxSize, (int)Math.Round(Height * factor)));
            if (newWidth == Width && newHeight == Height) return;

            var centerX = Left + Width / 2;
            var centerY = Top + Height / 2;
            SetBounds(centerX - newWidth / 2, centerY - newHeight / 2, newWidth, newHeight);

            wheelSaveTimer.Stop();
            wheelSaveTimer.Start();
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
        }

        protected override void OnPaint(PaintEventArgs e)
        {
        }

        protected override void WndProc(ref Message m)
        {
            switch (m.Msg)
            {
                case WM_NCHITTEST:
                {
                    var lp = m.LParam.ToInt64();
                    var screenPoint = new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF));
                    var p = PointToClient(screenPoint);
                    var left = p.X < ResizeGrip;
                    var right = p.X >= Width - ResizeGrip;
                    var top = p.Y < ResizeGrip;
                    var bottom = p.Y >= Height - ResizeGrip;
                    int hit = 2;   // HTCAPTION: dragging anywhere moves the window
                    if (top && left) hit = 13;
                    else if (top && right) hit = 14;
                    else if (bottom && left) hit = 16;
                    else if (bottom && right) hit = 17;
                    else if (left) hit = 10;
                    else if (right) hit = 11;
                    else if (top) hit = 12;
                    else if (bottom) hit = 15;
                    m.Result = (IntPtr)hit;
                    return;
                }
                case WM_MOUSEWHEEL:
                {
                    var delta = (short)((m.WParam.ToInt64() >> 16) & 0xFFFF);
                    ResizeByWheel(delta);
                    m.Result = IntPtr.Zero;
                    return;
                }
                case WM_RBUTTONUP:
                    openSettings();   // locked position: the right-click arrives as a normal client click
                    return;
                case WM_NCRBUTTONDOWN:
                    return;
                case WM_NCRBUTTONUP:
                    openSettings();
                    return;
                case WM_NCLBUTTONDBLCLK:
                    return;   // no maximize on double click
            }

            base.WndProc(ref m);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                wheelSaveTimer.Stop();
                wheelSaveTimer.Dispose();
                layerTimer.Stop();
                layerTimer.Dispose();
                renderer.Dispose();
                ReleaseFrame();
            }

            base.Dispose(disposing);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint { public int x; public int y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeSize { public int cx; public int cy; }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct BlendFunction
        {
            public byte BlendOp;
            public byte BlendFlags;
            public byte SourceConstantAlpha;
            public byte AlphaFormat;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeBitmapInfoHeader
        {
            public uint Size;
            public int Width;
            public int Height;
            public ushort Planes;
            public ushort BitCount;
            public uint Compression;
            public uint SizeImage;
            public int XPelsPerMeter;
            public int YPelsPerMeter;
            public uint ColorsUsed;
            public uint ColorsImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeBitmapInfo
        {
            public NativeBitmapInfoHeader Header;
            public uint Colors;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref NativePoint pptDst, ref NativeSize psize,
            IntPtr hdcSrc, ref NativePoint pptSrc, int crKey, ref BlendFunction pblend, int dwFlags);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int index);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder className, int maxCount);

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateCompatibleDC(IntPtr hDC);

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern IntPtr CreateDIBSection(IntPtr hdc, ref NativeBitmapInfo bitmapInfo, uint usage,
            out IntPtr bits, IntPtr section, uint offset);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);
    }
}