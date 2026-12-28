using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Media;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("PrimeClicker")]
[assembly: AssemblyCompany("BeWuP_strv")]
[assembly: AssemblyCopyright("BeWuP_strv")]
[assembly: AssemblyProduct("PrimeClicker")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace PrimeClickerApp
{
    static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)]
        public struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Explicit)]
        public struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
        [StructLayout(LayoutKind.Sequential)]
        public struct INPUT { public uint type; public InputUnion u; }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint SendInput(uint n, INPUT[] inputs, int size);
        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
        [DllImport("user32.dll")]
        public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        [DllImport("user32.dll")]
        public static extern uint MapVirtualKey(uint code, uint mapType);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetKeyNameText(int lParam, StringBuilder text, int size);
        [DllImport("user32.dll")]
        public static extern int GetSystemMetrics(int index);
        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hWnd, int attr, ref int value, int size);
        [DllImport("winmm.dll")]
        public static extern uint timeBeginPeriod(uint ms);
        [DllImport("winmm.dll")]
        public static extern uint timeEndPeriod(uint ms);
    }

    static class KeyInfo
    {
        // Devuelve el código de escaneo y si la tecla es "extendida" (flechas, Supr, etc.)
        public static ushort Scan(Keys key, out bool extended)
        {
            uint sc = Native.MapVirtualKey((uint)key, 4);
            int prefix = (int)(sc >> 8);
            extended = prefix == 0xE0 || prefix == 0xE1;
            switch (key)
            {
                case Keys.Left: case Keys.Right: case Keys.Up: case Keys.Down:
                case Keys.Insert: case Keys.Delete: case Keys.Home: case Keys.End:
                case Keys.PageUp: case Keys.PageDown: case Keys.NumLock: case Keys.Divide:
                case Keys.Apps:
                    extended = true; break;
            }
            return (ushort)(sc & 0xFF);
        }

        public static string Name(Keys key)
        {
            if (key == Keys.None) return "(ninguna)";
            if (key >= Keys.F1 && key <= Keys.F24) return key.ToString();
            bool ext;
            ushort scan = Scan(key, out ext);
            if (scan != 0)
            {
                StringBuilder sb = new StringBuilder(64);
                if (Native.GetKeyNameText((scan << 16) | (ext ? 1 << 24 : 0), sb, sb.Capacity) > 0)
                    return sb.ToString();
            }
            return key.ToString();
        }
    }

    class ClickAction
    {
        public bool IsKey;
        public int Button;      // 0 izquierdo, 1 derecho, 2 central
        public Keys Key;

        public void Send(bool down)
        {
            Native.INPUT i = new Native.INPUT();
            if (IsKey)
            {
                bool ext;
                i.type = 1;
                i.u.ki.wVk = (ushort)Key;
                i.u.ki.wScan = KeyInfo.Scan(Key, out ext);
                i.u.ki.dwFlags = (ext ? 1u : 0u) | (down ? 0u : 2u);
            }
            else
            {
                int b = Button;
                // Si Windows tiene los botones intercambiados, se compensa
                if (b < 2 && Native.GetSystemMetrics(23) != 0) b = 1 - b;
                uint flag = b == 0 ? 0x0002u : b == 1 ? 0x0008u : 0x0020u;
                i.type = 0;
                i.u.mi.dwFlags = down ? flag : flag << 1;
            }
            Native.SendInput(1, new[] { i }, Marshal.SizeOf(typeof(Native.INPUT)));
        }
    }

    class Clicker
    {
        Thread thread;
        ManualResetEvent stop;

        public bool Running { get { return thread != null; } }

        public void Start(ClickAction action, long intervalMs, int offsetMs)
        {
            if (Running) return;
            ManualResetEvent ev = new ManualResetEvent(false);
            stop = ev;
            thread = new Thread(delegate() { Loop(action, intervalMs, offsetMs, ev); });
            thread.IsBackground = true;
            thread.Priority = ThreadPriority.AboveNormal;
            thread.Start();
        }

        public void Stop()
        {
            if (!Running) return;
            stop.Set();
            thread.Join();
            stop.Close();
            thread = null;
        }

        static void Loop(ClickAction action, long interval, int offset, ManualResetEvent stop)
        {
            Random rnd = new Random();
            Native.timeBeginPeriod(1);
            try
            {
                Stopwatch sw = Stopwatch.StartNew();
                long next = 0;
                while (!stop.WaitOne(0))
                {
                    long delay = interval;
                    if (offset > 0) delay += rnd.Next(-offset, offset + 1);
                    if (delay < 1) delay = 1;

                    // Pulsación breve: muchos juegos ignoran las de duración cero
                    int hold = (int)Math.Min(10, delay / 3);
                    action.Send(true);
                    if (hold > 0) stop.WaitOne(hold);
                    action.Send(false);

                    // Se programa sobre la hora prevista para no acumular retraso
                    next += delay;
                    long now = sw.ElapsedMilliseconds;
                    if (next < now) next = now;
                    long left;
                    while ((left = next - sw.ElapsedMilliseconds) > 0)
                        if (stop.WaitOne((int)Math.Min(left, 60000))) return;
                }
            }
            finally { Native.timeEndPeriod(1); }
        }
    }

    class BaseForm : Form
    {
        // Factor de tamaño de todas las ventanas; las medidas del código son para 1920x1080 al 100 %
        static float factor = ScreenFactor();

        static float ScreenFactor()
        {
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
                return ComputeFactor(g.DpiX / 96f, Screen.PrimaryScreen.Bounds.Size);
        }

        // Lo mayor entre la escala de Windows y la resolución, sin salirse nunca de la pantalla
        static float ComputeFactor(float dpiScale, Size screen)
        {
            float byResolution = Math.Min(screen.Width / 1920f, screen.Height / 1080f);
            float fits = Math.Min(screen.Width / 500f, screen.Height / 440f);
            return Math.Min(Math.Max(1f, Math.Max(dpiScale, byResolution)), fits);
        }

        protected static int S(int v) { return (int)Math.Round(v * factor); }
        protected static Size S(int w, int h) { return new Size(S(w), S(h)); }

        protected BaseForm()
        {
            AutoScaleMode = AutoScaleMode.None;
            Font = new Font("Segoe UI", 12f * factor, GraphicsUnit.Pixel);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico"))
                Icon = new Icon(s);
        }

        // ---------- Modo oscuro ----------

        public static bool Dark;
        static readonly Color Back = Color.FromArgb(32, 32, 32), Field = Color.FromArgb(48, 48, 48),
            Hover = Color.FromArgb(64, 64, 64), Line = Color.FromArgb(90, 90, 90),
            Fore = Color.FromArgb(240, 240, 240), Dim = Color.FromArgb(135, 135, 135), Accent = Color.FromArgb(0, 200, 240);
        readonly HashSet<Control> hooked = new HashSet<Control>();

        protected static Color TextColor { get { return Dark ? Fore : SystemColors.ControlText; } }
        protected static Color ErrorColor { get { return Dark ? Color.FromArgb(255, 120, 120) : Color.Firebrick; } }
        protected static Color OkColor { get { return Dark ? Color.FromArgb(90, 220, 120) : Color.Green; } }

        public virtual void ApplyTheme()
        {
            BackColor = Dark ? Back : SystemColors.Control;
            ForeColor = TextColor;
            foreach (Control c in Controls) Theme(c);
            if (IsHandleCreated) ThemeTitleBar();
            Invalidate(true);
        }

        void Theme(Control c)
        {
            if (c is GifOnce) return;
            if (c is NumericUpDown || c is ComboBox)
            {
                c.BackColor = Dark ? Field : SystemColors.Window;
                c.ForeColor = Dark ? Fore : SystemColors.WindowText;
                ComboBox combo = c as ComboBox;
                if (combo != null) combo.FlatStyle = Dark ? FlatStyle.Flat : FlatStyle.Standard;
                else if (hooked.Add(c)) c.Controls[0].Paint += PaintArrows;
                return;
            }
            if (hooked.Add(c)) c.Paint += PaintDark;
            foreach (Control child in c.Controls) Theme(child);
        }

        void ThemeTitleBar()
        {
            int on = Dark ? 1 : 0;
            // El atributo es 20 en Windows actuales y 19 en los primeros Windows 10
            if (Native.DwmSetWindowAttribute(Handle, 20, ref on, 4) != 0)
                Native.DwmSetWindowAttribute(Handle, 19, ref on, 4);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (Dark) ThemeTitleBar();
        }

        // Windows no ofrece estos controles en oscuro: se dibujan encima del aspecto normal
        static void PaintDark(object sender, PaintEventArgs e)
        {
            if (!Dark) return;
            Control c = (Control)sender;
            Graphics g = e.Graphics;
            Rectangle r = c.ClientRectangle;
            Color text = c.Enabled ? Fore : Dim;
            const TextFormatFlags left = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine;

            if (c is Label)
            {
                if (c.Enabled) return;
                g.Clear(Back);
                TextRenderer.DrawText(g, c.Text, c.Font, r, Dim, TextFormatFlags.Left);
            }
            else if (c is GroupBox)
            {
                g.Clear(Back);
                Size ts = TextRenderer.MeasureText(g, c.Text, c.Font);
                using (Pen p = new Pen(Line))
                    g.DrawRectangle(p, 0, ts.Height / 2, r.Width - 1, r.Height - ts.Height / 2 - 1);
                Rectangle tr = new Rectangle(S(7), 0, ts.Width, ts.Height);
                using (Brush b = new SolidBrush(Back)) g.FillRectangle(b, tr);
                TextRenderer.DrawText(g, c.Text, c.Font, tr, text, TextFormatFlags.HorizontalCenter);
            }
            else if (c is Button)
            {
                bool over = c.Enabled && r.Contains(c.PointToClient(Control.MousePosition));
                g.Clear(!c.Enabled ? Back : over && !c.Capture ? Hover : Field);
                using (Pen p = new Pen(c.Focused ? Accent : c.Enabled ? Line : Hover))
                    g.DrawRectangle(p, 0, 0, r.Width - 1, r.Height - 1);
                TextRenderer.DrawText(g, c.Text, c.Font, r, text,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            }
            else if (c is CheckBox || c is RadioButton)
            {
                bool radio = c is RadioButton;
                bool on = radio ? ((RadioButton)c).Checked : ((CheckBox)c).Checked;
                g.Clear(Back);
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                int s = S(13);
                Rectangle box = new Rectangle(1, (r.Height - s) / 2, s, s);
                Color mark = c.Enabled ? Accent : Dim;
                using (Brush fill = new SolidBrush(on ? mark : Field))
                using (Pen edge = new Pen(on || c.Focused ? mark : Dim))
                {
                    if (radio) { g.FillEllipse(fill, box); g.DrawEllipse(edge, box); }
                    else { g.FillRectangle(fill, box); g.DrawRectangle(edge, box); }
                }
                if (on && radio)
                    using (Brush b = new SolidBrush(Back))
                        g.FillEllipse(b, box.X + s * 0.3f, box.Y + s * 0.3f, s * 0.4f, s * 0.4f);
                else if (on)
                    using (Pen p = new Pen(Back, s / 7f))
                        g.DrawLines(p, new[] { new PointF(box.X + s * 0.2f, box.Y + s * 0.5f),
                            new PointF(box.X + s * 0.42f, box.Y + s * 0.73f), new PointF(box.X + s * 0.8f, box.Y + s * 0.27f) });
                TextRenderer.DrawText(g, c.Text, c.Font, new Rectangle(s + S(4), 0, r.Width - s - S(4), r.Height), text, left);
            }
        }

        // Lista desplegable que en modo oscuro dibuja su propio borde y flecha
        protected class ThemedCombo : ComboBox
        {
            protected override void WndProc(ref Message m)
            {
                base.WndProc(ref m);
                if (m.Msg != 0x000F || !Dark) return;   // WM_PAINT
                using (Graphics g = Graphics.FromHwnd(Handle))
                {
                    Rectangle r = ClientRectangle;
                    g.Clear(Enabled ? Field : Back);
                    using (Pen p = new Pen(Focused ? Accent : Enabled ? Dim : Line))
                        g.DrawRectangle(p, 0, 0, r.Width - 1, r.Height - 1);
                    TextRenderer.DrawText(g, Text, Font, new Rectangle(S(2), 0, r.Width - S(20), r.Height), Enabled ? Fore : Dim,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    float x = r.Width - S(10), y = r.Height / 2f, a = S(4);
                    using (Pen p = new Pen(Enabled ? Fore : Dim, S(3) / 2f))
                        g.DrawLines(p, new[] { new PointF(x - a, y - a / 2), new PointF(x, y + a / 2), new PointF(x + a, y - a / 2) });
                }
            }
        }

        static void PaintArrows(object sender, PaintEventArgs e)
        {
            if (!Dark) return;
            Control c = (Control)sender;
            Graphics g = e.Graphics;
            g.Clear(Hover);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            float x = c.Width / 2f, h = c.Height, a = c.Width * 0.2f;
            using (Brush b = new SolidBrush(c.Enabled ? Fore : Dim))
            {
                g.FillPolygon(b, new[] { new PointF(x - a, h * 0.25f + a / 2), new PointF(x + a, h * 0.25f + a / 2), new PointF(x, h * 0.25f - a / 2) });
                g.FillPolygon(b, new[] { new PointF(x - a, h * 0.75f - a / 2), new PointF(x + a, h * 0.75f - a / 2), new PointF(x, h * 0.75f + a / 2) });
            }
        }

        protected static T Put<T>(Control parent, T c, int x, int y, int w, int h) where T : Control
        {
            c.SetBounds(S(x), S(y), S(w), S(h));
            parent.Controls.Add(c);
            return c;
        }

        protected static Label Lbl(Control parent, string text, int x, int y)
        {
            Label l = new Label();
            l.Text = text;
            l.AutoSize = true;
            l.Location = new Point(S(x), S(y));
            parent.Controls.Add(l);
            return l;
        }
    }

    // Ventana que espera a que se pulse una tecla
    class KeyPicker : BaseForm
    {
        readonly Func<Keys, string> validate;
        readonly Label message;
        public Keys Picked;

        public KeyPicker(Func<Keys, string> validate)
        {
            this.validate = validate;
            SuspendLayout();
            Text = "Elegir tecla";
            ClientSize = S(330, 110);
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            message = Put(this, new Label(), 10, 10, 310, 90);
            message.TextAlign = ContentAlignment.MiddleCenter;
            message.Text = "Pulsa la tecla que quieras usar\n(Esc para cancelar)";
            ResumeLayout(false);
            ApplyTheme();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            Keys key = keyData & Keys.KeyCode;
            if (key == Keys.Escape) { DialogResult = DialogResult.Cancel; return true; }
            string error = validate(key);
            if (error == null) { Picked = key; DialogResult = DialogResult.OK; }
            else
            {
                message.ForeColor = ErrorColor;
                message.Text = error + "\nPulsa otra tecla (Esc para cancelar)";
            }
            return true;
        }
    }

    class OptionsForm : BaseForm
    {
        public OptionsForm(MainForm main)
        {
            SuspendLayout();
            Text = "Opciones";
            ClientSize = S(340, 172);
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            Lbl(this, "Tecla iniciar / detener:", 14, 22);
            Button change = Put(this, new Button(), 170, 16, 156, 28);
            change.Name = "hotkey";
            change.Text = KeyInfo.Name(main.HotKey);
            change.Click += delegate
            {
                using (KeyPicker p = new KeyPicker(main.CheckHotKey))
                    if (p.ShowDialog(this) == DialogResult.OK)
                    {
                        main.HotKey = p.Picked;
                        main.SaveSettings();
                        change.Text = KeyInfo.Name(p.Picked);
                    }
            };
            CheckBox mute = Put(this, new CheckBox(), 16, 58, 310, 24);
            mute.Text = "Silenciar el sonido al abrir el programa";
            mute.Checked = main.Muted;
            mute.CheckedChanged += delegate { main.Muted = mute.Checked; main.SaveSettings(); };
            CheckBox dark = Put(this, new CheckBox(), 16, 86, 310, 24);
            dark.Text = "Modo oscuro";
            dark.Checked = Dark;
            dark.CheckedChanged += delegate
            {
                Dark = dark.Checked;
                ApplyTheme();
                main.ApplyTheme();
                main.SaveSettings();
            };
            Lbl(this, "Autor: BeWuP_strv", 14, 137);
            Button ok = Put(this, new Button(), 236, 130, 90, 28);
            ok.Text = "Cerrar";
            ok.DialogResult = DialogResult.OK;
            CancelButton = ok;
            ResumeLayout(false);
            ApplyTheme();
        }
    }

    // Reproduce un GIF incrustado una sola vez, ocupando todo el espacio, y avisa al terminar
    class GifOnce : Control
    {
        readonly Bitmap gif;
        readonly int[] frameEnd;    // instante (ms) en que acaba cada fotograma
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        readonly Stopwatch clock = new Stopwatch();
        int frame;

        public GifOnce(string resource, int durationMs, Action finished)
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            BackColor = Color.Black;
            Dock = DockStyle.Fill;
            gif = new Bitmap(Assembly.GetExecutingAssembly().GetManifestResourceStream(resource));
            byte[] delays = gif.GetPropertyItem(0x5100).Value;  // centésimas de segundo
            frameEnd = new int[gif.GetFrameCount(System.Drawing.Imaging.FrameDimension.Time)];
            int total = 0;
            for (int i = 0; i < frameEnd.Length; i++)
                frameEnd[i] = total += Math.Max(2, BitConverter.ToInt32(delays, i * 4)) * 10;
            // Se acelera o ralentiza para que dure exactamente lo pedido
            for (int i = 0; i < frameEnd.Length; i++)
                frameEnd[i] = (int)((long)frameEnd[i] * durationMs / total);

            timer.Interval = 15;
            timer.Tick += delegate
            {
                int next = frame;
                while (next < frameEnd.Length && clock.ElapsedMilliseconds >= frameEnd[next]) next++;
                if (next == frameEnd.Length) { timer.Stop(); finished(); return; }
                if (next == frame) return;
                frame = next;
                gif.SelectActiveFrame(System.Drawing.Imaging.FrameDimension.Time, frame);
                Invalidate();
            };
        }

        public void Play() { clock.Start(); timer.Start(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            // Se ajusta sin deformarlo; el resto queda negro, como las franjas del propio GIF
            float k = Math.Min((float)Width / gif.Width, (float)Height / gif.Height);
            float w = gif.Width * k, h = gif.Height * k;
            e.Graphics.DrawImage(gif, (Width - w) / 2, (Height - h) / 2, w, h);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { timer.Dispose(); gif.Dispose(); }
            base.Dispose(disposing);
        }
    }

    class MainForm : BaseForm
    {
        const int WM_HOTKEY = 0x0312;
        const uint MOD_CONTROL = 2, MOD_SHIFT = 4, MOD_NOREPEAT = 0x4000;

        public Keys HotKey = Keys.F6;
        public bool Muted;
        Keys clickKey = Keys.None;
        readonly Clicker clicker = new Clicker();
        readonly string iniPath = Path.ChangeExtension(Application.ExecutablePath, ".ini");

        GroupBox gInterval, gOffset, gAction;
        NumericUpDown hours, mins, secs, millis, offset;
        CheckBox useOffset;
        RadioButton rMouse, rKey;
        ComboBox button;
        Button pickKey, start, stopBtn, options;
        Label status;
        GifOnce egg;
        bool statusIsError;

        public MainForm()
        {
            SuspendLayout();
            Text = "PrimeClicker";
            ClientSize = S(460, 330);
            StartPosition = FormStartPosition.CenterScreen;

            gInterval = Group("Intervalo entre clics", 10, 60);
            hours = Num(gInterval, 12, 999, 0); Lbl(gInterval, "horas", 72, 27);
            mins = Num(gInterval, 118, 99, 0); Lbl(gInterval, "min", 178, 27);
            secs = Num(gInterval, 216, 99, 0); Lbl(gInterval, "seg", 276, 27);
            millis = Num(gInterval, 312, 999999, 100); Lbl(gInterval, "ms", 382, 27);
            millis.Width = S(66);

            gOffset = Group("Offset aleatorio", 78, 60);
            useOffset = Put(gOffset, new CheckBox(), 14, 24, 190, 24);
            useOffset.Text = "Variar el intervalo en  ±";
            offset = Num(gOffset, 210, 999999, 40);
            offset.Width = S(66);
            offset.Enabled = false;
            Lbl(gOffset, "ms", 280, 27);
            useOffset.CheckedChanged += delegate { offset.Enabled = useOffset.Checked; };

            gAction = Group("Qué pulsar", 146, 92);
            rMouse = Put(gAction, new RadioButton(), 14, 24, 130, 24);
            rMouse.Text = "Clic del ratón";
            rMouse.Checked = true;
            button = Put(gAction, new ThemedCombo(), 150, 24, 160, 24);
            button.DropDownStyle = ComboBoxStyle.DropDownList;
            button.Items.AddRange(new object[] { "Izquierdo", "Derecho", "Central" });
            button.SelectedIndex = 0;
            rKey = Put(gAction, new RadioButton(), 14, 56, 130, 24);
            rKey.Text = "Tecla";
            pickKey = Put(gAction, new Button(), 149, 54, 162, 28);
            pickKey.Click += delegate { PickClickKey(); };
            rKey.CheckedChanged += delegate { UpdateUi(); };

            start = Put(this, new Button(), 10, 250, 160, 40);
            start.Click += delegate { StartClicking(); };
            stopBtn = Put(this, new Button(), 178, 250, 160, 40);
            stopBtn.Click += delegate { StopClicking(); };
            options = Put(this, new Button(), 346, 250, 104, 40);
            options.Text = "Opciones...";
            options.Click += delegate { ShowOptions(); };
            status = Put(this, new Label(), 10, 298, 440, 24);
            status.TextAlign = ContentAlignment.MiddleLeft;

            LoadSettings();
            ResumeLayout(false);
            PerformLayout();
            UpdateUi();
            SetStatus("Detenido", false);
            ApplyTheme();
        }

        public override void ApplyTheme()
        {
            base.ApplyTheme();
            ColorStatus();
        }

        GroupBox Group(string title, int y, int h)
        {
            GroupBox g = Put(this, new GroupBox(), 10, y, 440, h);
            g.Text = title;
            return g;
        }

        static NumericUpDown Num(Control parent, int x, int max, int value)
        {
            NumericUpDown n = Put(parent, new NumericUpDown(), x, 24, 56, 24);
            n.Maximum = max;
            n.Value = value;
            n.TextAlign = HorizontalAlignment.Right;
            return n;
        }

        // ---------- Iniciar / detener ----------

        void StartClicking()
        {
            if (clicker.Running || egg != null) return;
            if (hours.Value == 67 && mins.Value == 67 && secs.Value == 67 && millis.Value == 67) { PlayEasterEgg(); return; }
            long ms = (((long)hours.Value * 60 + (long)mins.Value) * 60 + (long)secs.Value) * 1000 + (long)millis.Value;
            if (ms < 1) { SetStatus("El intervalo debe ser de al menos 1 ms.", true); return; }
            if (rKey.Checked && clickKey == Keys.None) { SetStatus("Elige primero la tecla que quieres pulsar.", true); return; }

            ClickAction a = new ClickAction();
            a.IsKey = rKey.Checked;
            a.Button = button.SelectedIndex;
            a.Key = clickKey;
            clicker.Start(a, ms, useOffset.Checked ? (int)offset.Value : 0);
            UpdateUi();
            ActiveControl = null;
            SetStatus("En marcha: pulsa " + KeyInfo.Name(HotKey) + " para detener", false);
        }

        void PlayEasterEgg()
        {
            hours.Value = mins.Value = secs.Value = 0;
            millis.Value = 100;
            SetStatus("Detenido", false);
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            egg = new GifOnce("easteregg.gif", 3997, EndEasterEgg);   // lo que dura easteregg.wav
            Controls.Add(egg);
            egg.BringToFront();
            Activate();
            Program.PlaySound("easteregg.wav");
            egg.Play();
        }

        void EndEasterEgg()
        {
            Controls.Remove(egg);
            egg.Dispose();
            egg = null;
        }

        void StopClicking()
        {
            clicker.Stop();
            UpdateUi();
            SetStatus("Detenido", false);
        }

        void UpdateUi()
        {
            bool run = clicker.Running;
            gInterval.Enabled = gOffset.Enabled = gAction.Enabled = options.Enabled = start.Enabled = !run;
            stopBtn.Enabled = run;
            button.Enabled = rMouse.Checked;
            pickKey.Enabled = rKey.Checked;
            pickKey.Text = clickKey == Keys.None ? "Elegir tecla..." : KeyInfo.Name(clickKey);
            start.Text = "Iniciar (" + KeyInfo.Name(HotKey) + ")";
            stopBtn.Text = "Detener (" + KeyInfo.Name(HotKey) + ")";
        }

        void SetStatus(string text, bool error)
        {
            status.Text = text;
            statusIsError = error;
            ColorStatus();
        }

        void ColorStatus()
        {
            status.ForeColor = statusIsError ? ErrorColor : clicker.Running ? OkColor : TextColor;
        }

        // En marcha, las teclas simuladas no deben accionar los botones de esta ventana
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            return clicker.Running || (egg != null && keyData != (Keys.Alt | Keys.F4)) || base.ProcessCmdKey(ref msg, keyData);
        }

        // ---------- Elección de teclas ----------

        static bool IsWin(Keys k) { return k == Keys.LWin || k == Keys.RWin; }

        string CheckClickKey(Keys k)
        {
            if (k == HotKey) return KeyInfo.Name(k) + " ya es la tecla de iniciar / detener.";
            if (IsWin(k)) return "La tecla Windows no se puede usar.";
            return null;
        }

        public string CheckHotKey(Keys k)
        {
            if (k == clickKey) return KeyInfo.Name(k) + " ya es la tecla que se autopulsa.";
            if (IsWin(k) || k == Keys.ShiftKey || k == Keys.ControlKey || k == Keys.Menu)
                return "Ctrl, Mayús, Alt y Windows no se pueden usar aquí.";
            // Comprueba que ningún otro programa la tenga reservada
            if (!Native.RegisterHotKey(Handle, 99, MOD_NOREPEAT, (uint)k))
                return KeyInfo.Name(k) + " ya la está usando otro programa.";
            Native.UnregisterHotKey(Handle, 99);
            return null;
        }

        void PickClickKey()
        {
            UnregisterKeys();
            using (KeyPicker p = new KeyPicker(CheckClickKey))
                if (p.ShowDialog(this) == DialogResult.OK) clickKey = p.Picked;
            AfterDialog();
        }

        void ShowOptions()
        {
            UnregisterKeys();
            using (OptionsForm f = new OptionsForm(this)) f.ShowDialog(this);
            AfterDialog();
        }

        void AfterDialog()
        {
            SetStatus("Detenido", false);
            RegisterKeys();
            UpdateUi();
            SaveSettings();
        }

        // ---------- Tecla global ----------

        void RegisterKeys()
        {
            if (!Native.RegisterHotKey(Handle, 1, MOD_NOREPEAT, (uint)HotKey))
                SetStatus(KeyInfo.Name(HotKey) + " la usa otro programa: cámbiala en Opciones.", true);
            // Las teclas F también responden con Mayús o Ctrl pulsados (p. ej. al correr en un juego)
            if (HotKey >= Keys.F1 && HotKey <= Keys.F24)
            {
                Native.RegisterHotKey(Handle, 2, MOD_NOREPEAT | MOD_SHIFT, (uint)HotKey);
                Native.RegisterHotKey(Handle, 3, MOD_NOREPEAT | MOD_CONTROL, (uint)HotKey);
            }
        }

        void UnregisterKeys()
        {
            for (int id = 1; id <= 3; id++) Native.UnregisterHotKey(Handle, id);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            RegisterKeys();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY)
            {
                if (clicker.Running) StopClicking(); else StartClicking();
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            clicker.Stop();
            UnregisterKeys();
            SaveSettings();
            base.OnFormClosing(e);
        }

        // ---------- Ajustes (archivo .ini junto al .exe) ----------

        public void SaveSettings()
        {
            try
            {
                File.WriteAllLines(iniPath, new[] {
                    "horas=" + (int)hours.Value, "minutos=" + (int)mins.Value,
                    "segundos=" + (int)secs.Value, "milisegundos=" + (int)millis.Value,
                    "usar_offset=" + (useOffset.Checked ? 1 : 0), "offset_ms=" + (int)offset.Value,
                    "modo_tecla=" + (rKey.Checked ? 1 : 0), "boton_raton=" + button.SelectedIndex,
                    "tecla=" + (int)clickKey, "tecla_iniciar=" + (int)HotKey,
                    "silenciar=" + (Muted ? 1 : 0), "modo_oscuro=" + (Dark ? 1 : 0) });
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        void LoadSettings()
        {
            Dictionary<string, int> d = new Dictionary<string, int>();
            try
            {
                if (!File.Exists(iniPath)) return;
                foreach (string line in File.ReadAllLines(iniPath))
                {
                    string[] p = line.Split('=');
                    int v;
                    if (p.Length == 2 && int.TryParse(p[1], out v)) d[p[0].Trim()] = v;
                }
            }
            catch (IOException) { return; }
            catch (UnauthorizedAccessException) { return; }

            SetNum(hours, d, "horas"); SetNum(mins, d, "minutos");
            SetNum(secs, d, "segundos"); SetNum(millis, d, "milisegundos");
            SetNum(offset, d, "offset_ms");
            useOffset.Checked = Get(d, "usar_offset", 0) == 1;
            rKey.Checked = Get(d, "modo_tecla", 0) == 1;
            rMouse.Checked = !rKey.Checked;
            button.SelectedIndex = Math.Max(0, Math.Min(2, Get(d, "boton_raton", 0)));
            Muted = Get(d, "silenciar", 0) == 1;
            Dark = Get(d, "modo_oscuro", 0) == 1;
            int hk = Get(d, "tecla_iniciar", (int)Keys.F6);
            if (hk > 7 && hk < 255) HotKey = (Keys)hk;
            int ck = Get(d, "tecla", 0);
            if (ck > 7 && ck < 255 && (Keys)ck != HotKey) clickKey = (Keys)ck;
        }

        static int Get(Dictionary<string, int> d, string key, int def)
        {
            int v;
            return d.TryGetValue(key, out v) ? v : def;
        }

        static void SetNum(NumericUpDown n, Dictionary<string, int> d, string key)
        {
            n.Value = Math.Max(n.Minimum, Math.Min(n.Maximum, Get(d, key, (int)n.Value)));
        }
    }

    static class Program
    {
        static SoundPlayer sound;

        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (!ClosePrevious())
            {
                MessageBox.Show("Ya hay un PrimeClicker abierto y no se puede cerrar (quizá se abrió como administrador).\nCiérralo y vuelve a intentarlo.",
                    "PrimeClicker", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            MainForm form = new MainForm();
            if (!form.Muted) PlaySound("inicio.wav");
            Application.Run(form);
        }

        public static void PlaySound(string resource)
        {
            try
            {
                sound = new SoundPlayer(Assembly.GetExecutingAssembly().GetManifestResourceStream(resource));
                sound.Play();
            }
            catch (Exception) { }   // Sin sonido el programa funciona igual
        }

        // Solo puede haber un PrimeClicker: se cierran los que se abrieron antes que este
        static bool ClosePrevious()
        {
            bool ok = true;
            using (Process me = Process.GetCurrentProcess())
                foreach (Process p in Process.GetProcesses())
                    using (p)
                    {
                        try
                        {
                            if (p.Id == me.Id || p.SessionId != me.SessionId || !IsPrimeClicker(p)) continue;
                            int order = p.StartTime.CompareTo(me.StartTime);
                            if (order > 0 || (order == 0 && p.Id > me.Id)) continue;
                            // Primero por las buenas, para que guarde sus ajustes
                            if (p.CloseMainWindow() && p.WaitForExit(2000)) continue;
                            p.Kill();
                            if (!p.WaitForExit(2000)) ok = false;
                        }
                        catch (InvalidOperationException) { }   // Se cerró mientras tanto
                        catch (System.ComponentModel.Win32Exception)
                        {
                            try { if (!p.WaitForExit(500)) ok = false; }
                            catch (Exception) { ok = false; }
                        }
                    }
            return ok;
        }

        // Se reconoce aunque se haya cambiado el nombre del .exe
        static bool IsPrimeClicker(Process p)
        {
            bool byName = p.ProcessName.StartsWith("PrimeClicker", StringComparison.OrdinalIgnoreCase);
            if (!byName && p.MainWindowTitle != "PrimeClicker") return false;
            try { return p.MainModule.FileVersionInfo.ProductName == "PrimeClicker"; }
            catch (System.ComponentModel.Win32Exception) { return byName; }
        }
    }
}
