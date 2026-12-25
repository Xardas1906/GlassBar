using System.Drawing;
using System.Windows.Forms;

namespace GlassBar;

/// <summary>Farbe irgendwo vom Bildschirm aufnehmen: Klick kopiert den Farbwert, Esc oder Rechtsklick bricht ab.</summary>
internal static class ColorPicker
{
    private static bool _open;

    public static void Start(Action<string> picked)
    {
        if (_open) return;
        _open = true;
        // Erst das Bild festhalten, dann das (fast) unsichtbare Fenster darüber: so verfälscht es die Farbe nicht
        var all = SystemInformation.VirtualScreen;
        var shot = new Bitmap(all.Width, all.Height);
        using (var g = Graphics.FromImage(shot)) g.CopyFromScreen(all.Location, Point.Empty, all.Size);
        string Hex(Point p)
        {
            var c = shot.GetPixel(Math.Clamp(p.X - all.X, 0, all.Width - 1), Math.Clamp(p.Y - all.Y, 0, all.Height - 1));
            return $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        }

        var tip = new Tip();
        var cover = new Form
        {
            FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, AutoScaleMode = AutoScaleMode.None,
            Bounds = all, Opacity = 0.01, TopMost = true, ShowInTaskbar = false, Cursor = Cursors.Cross, KeyPreview = true,
        };
        void Update()
        {
            var p = Cursor.Position;
            tip.Show(Hex(p), p);
        }
        cover.MouseMove += (_, _) => Update();
        cover.KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) cover.Close(); };
        cover.Deactivate += (_, _) => cover.BeginInvoke(cover.Close);
        cover.MouseDown += (_, e) =>
        {
            string hex = Hex(Cursor.Position);
            cover.Close();
            if (e.Button == MouseButtons.Left) picked(hex);
        };
        cover.FormClosed += (_, _) => { _open = false; tip.Dispose(); shot.Dispose(); };
        cover.Show();
        cover.Bounds = all;
        cover.Activate();
        Update();
    }

    /// <summary>Kleines Feld neben dem Mauszeiger mit Farbe und Wert.</summary>
    private sealed class Tip : Form
    {
        private string _hex = "#000000";

        public Tip()
        {
            FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.Manual; AutoScaleMode = AutoScaleMode.None;
            ShowInTaskbar = false; TopMost = true; Size = new Size(116, 34); BackColor = Color.FromArgb(28, 28, 28); DoubleBuffered = true;
        }

        protected override bool ShowWithoutActivation => true;
        protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= 0x08000000 | 0x80 | 0x20; return p; } } // nie aktiv, klickdurchlässig

        public void Show(string hex, Point at)
        {
            _hex = hex;
            var s = Screen.FromPoint(at).Bounds;
            Location = new Point(at.X + 20 + Width > s.Right ? at.X - 20 - Width : at.X + 20, at.Y + 20 + Height > s.Bottom ? at.Y - 20 - Height : at.Y + 20);
            if (!Visible) Show();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            using var b = new SolidBrush(ColorTranslator.FromHtml(_hex));
            e.Graphics.FillRectangle(b, 6, 6, 22, 22);
            using var f = new Font("Segoe UI", 14, GraphicsUnit.Pixel);
            TextRenderer.DrawText(e.Graphics, _hex, f, new Point(34, 7), Color.White);
        }
    }
}
