using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Regex = System.Text.RegularExpressions.Regex;
using RegexOptions = System.Text.RegularExpressions.RegexOptions;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using WF = System.Windows.Forms;
using SD = System.Drawing;

namespace RevitMcpBridge
{
    // ===================== UI theme: Fluent 2 base + Carbon-style status pills =====================
    // One place for colours, fonts and control styling of the Bridge window.
    // Fluent 2 (Microsoft): white surfaces, Segoe UI, soft borders, one primary blue button per window.
    // Carbon (IBM): status tags as rounded pills with a soft solid fill and no border.
    // one entry of the left menu (Fluent navigation item: selected = soft blue + brand bar on the left)
    // item of the segmented tabs (Ui.SegNav): selected = filled primary, the rest on the field colour
    class SegItem : NavItem
    {
        protected override void OnPaint(WF.PaintEventArgs e)
        {
            var g = e.Graphics;
            using (var b = new SD.SolidBrush(Ui.NavBack)) g.FillRectangle(b, ClientRectangle);
            if (Selected || hover)
            {
                var old = g.SmoothingMode; g.SmoothingMode = SD.Drawing2D.SmoothingMode.AntiAlias;
                using (var path = Ui.RoundRect(new SD.RectangleF(0, 0, Width - 1, Height - 1), 6))
                using (var b = new SD.SolidBrush(Selected ? Ui.Brand : SD.Color.FromArgb(229, 231, 234))) g.FillPath(b, path);
                g.SmoothingMode = old;
            }
            string text = Badge == "" ? Text : Text + "  " + Badge;
            using (var font = new SD.Font(Selected ? Ui.SemiboldFamily : Ui.TextFamily, Font.Size))
                WF.TextRenderer.DrawText(g, text, font, ClientRectangle, Selected ? SD.Color.White : Ui.Text,
                    WF.TextFormatFlags.HorizontalCenter | WF.TextFormatFlags.VerticalCenter | WF.TextFormatFlags.SingleLine | WF.TextFormatFlags.EndEllipsis);
        }
    }

    class NavItem : WF.Control
    {
        public WF.TabPage Page; public bool Selected; public string Badge = ""; protected bool hover;
        public NavItem()
        {
            SetStyle(WF.ControlStyles.UserPaint | WF.ControlStyles.AllPaintingInWmPaint | WF.ControlStyles.OptimizedDoubleBuffer | WF.ControlStyles.ResizeRedraw, true);
            Cursor = WF.Cursors.Hand;
            MouseEnter += delegate { hover = true; Invalidate(); };
            MouseLeave += delegate { hover = false; Invalidate(); };
        }
        protected override void OnPaint(WF.PaintEventArgs e)
        {
            // design system (22 Oct 2026): selected = rounded Primary-50 item with primary semibold text, no bar
            var g = e.Graphics;
            using (var b = new SD.SolidBrush(Ui.NavBack)) g.FillRectangle(b, ClientRectangle);
            if (Selected || hover)
            {
                var old0 = g.SmoothingMode; g.SmoothingMode = SD.Drawing2D.SmoothingMode.AntiAlias;
                using (var path = Ui.RoundRect(new SD.RectangleF(0, 1, Width - 1, Height - 2), 8))
                using (var b = new SD.SolidBrush(Selected ? Ui.Selected : SD.Color.FromArgb(229, 231, 234))) g.FillPath(b, path);
                g.SmoothingMode = old0;
            }
            var font = Selected ? new SD.Font(Font.FontFamily.Name == Ui.TextFamily ? Ui.SemiboldFamily : Font.FontFamily.Name, Font.Size) : Font;
            int bw = 0;
            if (Badge != "")
            {
                // counter pill on the right (neutral grey; it only says "how many")
                var sz = WF.TextRenderer.MeasureText(g, Badge, Ui.Small, new SD.Size(int.MaxValue, int.MaxValue), WF.TextFormatFlags.NoPadding);
                bw = sz.Width + 14; int bh = 20;
                var r = new SD.Rectangle(Width - bw - 8, (Height - bh) / 2, bw, bh);
                var old = g.SmoothingMode; g.SmoothingMode = SD.Drawing2D.SmoothingMode.AntiAlias;
                using (var path = new SD.Drawing2D.GraphicsPath())
                {
                    path.AddArc(r.X, r.Y, bh, bh, 90, 180); path.AddArc(r.Right - bh, r.Y, bh, bh, 270, 180); path.CloseFigure();
                    using (var b = new SD.SolidBrush(Ui.Gray.Back)) g.FillPath(b, path);
                    using (var p = new SD.Pen(Ui.Gray.Border)) g.DrawPath(p, path);
                }
                g.SmoothingMode = old;
                WF.TextRenderer.DrawText(g, Badge, Ui.Small, r, Ui.Gray.Fore, WF.TextFormatFlags.VerticalCenter | WF.TextFormatFlags.HorizontalCenter | WF.TextFormatFlags.NoPrefix);
                bw += 10;
            }
            WF.TextRenderer.DrawText(g, Text, font, new SD.Rectangle(14, 0, Width - 18 - bw, Height), Selected ? Ui.Brand : SD.Color.FromArgb(77, 84, 97),
                                     WF.TextFormatFlags.VerticalCenter | WF.TextFormatFlags.Left | WF.TextFormatFlags.EndEllipsis | WF.TextFormatFlags.NoPrefix);
            if (Selected) font.Dispose();
        }
    }

    // dictionary that does not keep its keys alive (ConditionalWeakTable): per-control settings of the theme. A plain static
    // Dictionary kept every closed window (and the package it had read) in memory until Revit closed (16 Oct 2026)
    class WeakMap<K, V> where K : class
    {
        class Box { public V Value; }
        readonly System.Runtime.CompilerServices.ConditionalWeakTable<K, Box> t = new System.Runtime.CompilerServices.ConditionalWeakTable<K, Box>();
        public V this[K key]
        {
            get { Box b; if (!t.TryGetValue(key, out b)) throw new KeyNotFoundException(); return b.Value; }
            set { t.GetValue(key, k => new Box()).Value = value; }
        }
        public bool TryGetValue(K key, out V value) { Box b; if (t.TryGetValue(key, out b)) { value = b.Value; return true; } value = default(V); return false; }
        public bool Remove(K key) { return t.Remove(key); }
    }

    class Pill
    {
        public SD.Color Back, Fore, Border;
        public Pill(SD.Color b, SD.Color f, SD.Color border) { Back = b; Fore = f; Border = border; }
    }

    static class Ui
    {
        // colours of the design system: primary #0F4C53, cold neutrals, no beige, one typeface (Segoe UI)
        public static readonly SD.Color Page = SD.Color.FromArgb(247, 248, 250);   // surface-window
        public static readonly SD.Color Surface = SD.Color.White;
        public static readonly SD.Color Text = SD.Color.FromArgb(42, 46, 48);   // ink
        public static readonly SD.Color Text2 = SD.Color.FromArgb(95, 107, 115);   // ink-muted
        public static readonly SD.Color Border = SD.Color.FromArgb(221, 226, 230);   // border
        public static readonly SD.Color BorderStrong = SD.Color.FromArgb(200, 207, 213);   // border, control outline
        public static readonly SD.Color Hover = SD.Color.FromArgb(238, 241, 244);   // surface-field
        public static readonly SD.Color Selected = SD.Color.FromArgb(217, 232, 231);   // primary-tint
        public static readonly SD.Color Brand = SD.Color.FromArgb(15, 76, 83);   // primary
        public static readonly SD.Color BrandHover = SD.Color.FromArgb(11, 58, 64);   // primary, hover
        public static readonly SD.Color BrandPress = SD.Color.FromArgb(8, 45, 50);   // primary, pressed
        public static readonly SD.Color BrandSoft = SD.Color.FromArgb(217, 232, 231);   // primary-tint
        public static readonly SD.Color Disabled = SD.Color.FromArgb(238, 241, 244);   // surface-field
        public static readonly SD.Color DisabledText = SD.Color.FromArgb(95, 107, 115);   // ink-muted
        public static readonly SD.Color DangerColor = SD.Color.FromArgb(179, 38, 30);   // danger
        public static readonly SD.Color DangerHover = SD.Color.FromArgb(150, 32, 25);   // danger, hover
        // font (user, 22 Oct 2026): Segoe UI Variable (Windows 11, the native font closest to the design system's Inter), Segoe UI where
        // it is not installed (Windows 10). Windows code keeps writing "Segoe UI" / "Segoe UI Semibold": Apply maps them (MapFamily).
        public static readonly string TextFamily = Installed("Segoe UI Variable Text") ? "Segoe UI Variable Text" : "Segoe UI";
        public static readonly string SemiboldFamily = Installed("Segoe UI Variable Text Semibold") ? "Segoe UI Variable Text Semibold" : "Segoe UI Semibold";
        static bool Installed(string family)
        {
            try { using (var f = new SD.Font(family, 10f)) return f.Name == family; }   // a missing family comes back as Microsoft Sans Serif
            catch { return false; }
        }
        public static string MapFamily(string family)
        {
            return family == "Segoe UI" ? TextFamily : family == "Segoe UI Semibold" ? SemiboldFamily : family;
        }
        // whole-pixel sizes at 96 DPI (10.5 pt = 14 px = Fluent body, 9.75 pt = 13 px); fractional sizes render jagged with GDI
        public static readonly SD.Font Body = new SD.Font(TextFamily, 10.5f);
        public static readonly SD.Font Strong = new SD.Font(SemiboldFamily, 10.5f);
        public static readonly SD.Font Small = new SD.Font(TextFamily, 9.75f);

        // status tags = solid chips with white text (StatusChip); "Orange" shares the warning colour
        public static readonly Pill Red = new Pill(SD.Color.FromArgb(179, 38, 30), SD.Color.White, SD.Color.FromArgb(179, 38, 30));
        public static readonly Pill Green = new Pill(SD.Color.FromArgb(46, 125, 50), SD.Color.White, SD.Color.FromArgb(46, 125, 50));
        public static readonly Pill Amber = new Pill(SD.Color.FromArgb(138, 90, 18), SD.Color.White, SD.Color.FromArgb(138, 90, 18));
        public static readonly Pill Blue = new Pill(SD.Color.FromArgb(31, 95, 168), SD.Color.White, SD.Color.FromArgb(31, 95, 168));
        public static readonly Pill Orange = new Pill(SD.Color.FromArgb(138, 90, 18), SD.Color.White, SD.Color.FromArgb(138, 90, 18));
        public static readonly Pill Gray = new Pill(SD.Color.FromArgb(95, 107, 115), SD.Color.White, SD.Color.FromArgb(95, 107, 115));

        // Pill colour of a result in the Bridge window (Server.AddRecent writes "OK", "FAILED" or "FAILED (compile)").
        // status: the cell text. Returns red for FAILED, green for OK, grey otherwise.
        public static Pill PillFor(string status)
        {
            string s = (status ?? "").ToUpperInvariant();
            if (s.StartsWith("FAILED")) return Red;
            if (s.StartsWith("OK")) return Green;
            return Gray;
        }

        // ---------- left navigation (15 Oct 2026): the tabs of a window become a vertical menu on the left (sections only; the options
        // stay in rows on each page). Call BEFORE Ui.Apply, with the layout still in design px. The window grows by the menu width.
        public const int NavWidth = 180;
        static readonly WeakMap<WF.TabPage, NavItem> navItems = new WeakMap<WF.TabPage, NavItem>();
        // small counter at the right of a menu entry (e.g. "12" problems); "" hides it
        public static void NavBadge(WF.TabPage page, string text)
        {
            NavItem it;
            if (page != null && navItems.TryGetValue(page, out it)) { it.Badge = text ?? ""; it.Invalidate(); }
        }
        public static readonly SD.Color NavBack = SD.Color.FromArgb(238, 241, 244);   // surface-field

        public static WF.Panel SideNav(WF.Form f, WF.TabControl tabs)
        {
            int w = NavWidth, shift = w + 8;
            var nav = new WF.Panel { Location = new SD.Point(12, tabs.Top), Size = new SD.Size(w, tabs.Height), BackColor = NavBack,
                                     Anchor = WF.AnchorStyles.Top | WF.AnchorStyles.Bottom | WF.AnchorStyles.Left, AutoScroll = true };
            nav.Paint += (s, e) => { using (var p = new SD.Pen(Border)) e.Graphics.DrawLine(p, nav.Width - 1, 0, nav.Width - 1, nav.Height); };
            f.Controls.Add(nav);
            // window wider by the menu; the tab control (anchored on both sides) keeps its width after moving right
            f.Width += shift;
            tabs.Left += shift; tabs.Width -= shift;
            HideStrip(f, tabs);

            var items = new List<NavItem>();
            int y = 8;
            foreach (WF.TabPage p in tabs.TabPages)
            {
                var it = new NavItem { Text = p.Text, Location = new SD.Point(6, y), Size = new SD.Size(w - 14, 34), Page = p };
                it.Click += (s, e) => { tabs.SelectedTab = ((NavItem)s).Page; };
                navItems[p] = it; var pg = p; it.Disposed += delegate { navItems.Remove(pg); };
                items.Add(it); nav.Controls.Add(it); y += 36;
            }
            Action sync = () => { foreach (var it in items) { it.Selected = it.Page == tabs.SelectedTab; it.Invalidate(); } };
            tabs.SelectedIndexChanged += delegate { sync(); };
            sync();
            return nav;
        }

        // hide the tab strip; the pages get taller by the strip height: bottom rows move down / stretching lists grow (no empty band at the bottom)
        // (fixed value: reading tabs.DisplayRectangle here creates the control too early and breaks the anchors of the pages)
        static void HideStrip(WF.Form f, WF.TabControl tabs)
        {
            tabs.Appearance = WF.TabAppearance.FlatButtons; tabs.ItemSize = new SD.Size(0, 1); tabs.SizeMode = WF.TabSizeMode.Fixed;
            const int extra = 20;                              // tab strip height in design px (Segoe UI 9 pt)
            foreach (WF.TabPage p in tabs.TabPages)
                foreach (WF.Control c in p.Controls)
                {
                    bool T = (c.Anchor & WF.AnchorStyles.Top) != 0, B = (c.Anchor & WF.AnchorStyles.Bottom) != 0;
                    if (B && T) c.Height += extra; else if (B) c.Top += extra;
                }
            // no double frame: the tab control sits in a clipping panel slightly larger than its own border, so only the page shows
            var clip = new WF.Panel { Location = tabs.Location, Size = tabs.Size, Anchor = tabs.Anchor, BackColor = Page };
            int ti = f.Controls.GetChildIndex(tabs);
            f.Controls.Remove(tabs); f.Controls.Add(clip); f.Controls.SetChildIndex(clip, ti);
            tabs.Location = new SD.Point(-4, -5); tabs.Size = new SD.Size(clip.Width + 8, clip.Height + 9);
            tabs.Anchor = WF.AnchorStyles.Top | WF.AnchorStyles.Bottom | WF.AnchorStyles.Left | WF.AnchorStyles.Right;
            clip.Controls.Add(tabs);
        }

        // segmented tabs of the design system: one filled row above the pages instead of the tab strip. Call BEFORE Ui.Apply, in design px.
        public static WF.Panel SegNav(WF.Form f, WF.TabControl tabs)
        {
            const int h = 30, gap = 8, pad = 3;
            var seg = new WF.Panel { Location = tabs.Location, BackColor = NavBack, Anchor = WF.AnchorStyles.Top | WF.AnchorStyles.Left };
            f.Controls.Add(seg);
            tabs.Top += h + gap; tabs.Height -= h + gap;
            HideStrip(f, tabs);
            var items = new List<NavItem>();
            int x = pad;
            foreach (WF.TabPage p in tabs.TabPages)
            {
                int w = WF.TextRenderer.MeasureText(p.Text, f.Font).Width + 64;   // room for the badge count
                var it = new SegItem { Text = p.Text, Location = new SD.Point(x, pad), Size = new SD.Size(w, h - 2 * pad), Page = p };
                it.Click += (s, e) => { tabs.SelectedTab = ((NavItem)s).Page; };
                navItems[p] = it; var pg = p; it.Disposed += delegate { navItems.Remove(pg); };
                items.Add(it); seg.Controls.Add(it); x += w + 2;
            }
            seg.Size = new SD.Size(x + pad - 2, h);
            RoundBox(seg, NavBack);
            Action sync = () => { foreach (var it in items) { it.Selected = it.Page == tabs.SelectedTab; it.Invalidate(); } };
            tabs.SelectedIndexChanged += delegate { sync(); };
            sync();
            return seg;
        }

        // buttons (design px, before scaling): the text always fits (+ padding); bottom-bar buttons are all 32 px high (bottom edge kept)
        static void NormalizeButtons(WF.Control root)
        {
            foreach (WF.Control c in root.Controls)
            {
                var b = c as WF.Button;
                if (b != null && b.Visible && !string.IsNullOrEmpty(b.Text))
                {
                    int need = WF.TextRenderer.MeasureText(b.Text.Replace("&&", "&"), b.Font).Width + 28;
                    if (b.Width < need)
                    {
                        int d = need - b.Width;
                        if ((b.Anchor & WF.AnchorStyles.Right) != 0 && (b.Anchor & WF.AnchorStyles.Left) == 0) b.Left -= d;
                        b.Width = need;
                    }
                    if ((b.Anchor & WF.AnchorStyles.Bottom) != 0 && (b.Anchor & WF.AnchorStyles.Top) == 0 && b.Height != 32) { b.Top -= 32 - b.Height; b.Height = 32; }
                }
                if (c.HasChildren) NormalizeButtons(c);
            }
        }

        // rounded box (8 px, user design 22 Oct 2026): the corners are cut with a Region (parent colour shows) and the border is painted
        public static void RoundBox(WF.Control c, SD.Color border)
        {
            Func<SD.Rectangle, int, System.Drawing.Drawing2D.GraphicsPath> path = (r, rad) =>
            {
                var gp = new System.Drawing.Drawing2D.GraphicsPath(); int d = rad * 2;
                gp.AddArc(r.X, r.Y, d, d, 180, 90); gp.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                gp.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); gp.AddArc(r.X, r.Bottom - d, d, d, 90, 90); gp.CloseFigure(); return gp;
            };
            Action shape = () => { if (c.Width > 16 && c.Height > 16) c.Region = new SD.Region(path(new SD.Rectangle(0, 0, c.Width, c.Height), 10)); };
            c.SizeChanged += delegate { shape(); c.Invalidate(); };
            c.Paint += (s, e) =>
            {
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (var p = new SD.Pen(border)) using (var gp = path(new SD.Rectangle(0, 0, c.Width - 1, c.Height - 1), 10)) e.Graphics.DrawPath(p, gp);
            };
            shape();
        }

        // informative note under the title: for neutral facts (plain muted text); the yellow Banner is kept for prototypes / cautions
        public static WF.Label InfoBanner(string text, int width)
        {
            var l = new WF.Label
            {
                Text = text, Location = new SD.Point(12, 8), Size = new SD.Size(width, 28), TextAlign = SD.ContentAlignment.MiddleLeft,
                Font = new SD.Font("Segoe UI", 9f),   // design size, scaled by Apply (same as Banner)
                Anchor = WF.AnchorStyles.Top | WF.AnchorStyles.Left | WF.AnchorStyles.Right,
                ForeColor = Text2, AutoEllipsis = true
            };
            return l;
        }

        // section without a box (replaces GroupBox): small grey title + its controls; children keep their GroupBox coordinates (y >= 20)
        public static WF.Panel Section(string title, SD.Point location, SD.Size size, WF.AnchorStyles anchor)
        {
            var p = new WF.Panel { Location = location, Size = size, Anchor = anchor, BackColor = Surface };
            RoundBox(p, Border);
            p.Controls.Add(new WF.Label { Text = title.ToUpperInvariant(), Location = new SD.Point(10, 5), AutoSize = true, ForeColor = Text2, Font = new SD.Font("Segoe UI Semibold", 8.25f) });
            return p;
        }

        public static void Apply(WF.Form f, WF.Button primary)
        {
            // the form font is NOT changed: WinForms legacy auto-scale would move/resize every control and push the bottom ones out
            f.BackColor = Page; f.ForeColor = Text;
            WindowIcon(f);
            WhiteTitleBar(f);
            Header(f);
            NormalizeButtons(f);
            var tabs = FreezeTabAnchors(f);
            ScaleUp(f);                                  // 12 px design -> 14 px Fluent body, layout scaled to match
            StyleTree(f.Controls);
            if (primary != null) Primary(primary);
            ReleaseTabAnchors(f, tabs);
            FitClient(f);
            // Ctrl+Shift+D: writes the state of every table of this window to the log + a picture of the window (diagnostics; windows are modal,
            // so they cannot be inspected from outside while open)
            f.KeyPreview = true;
            f.KeyDown += (s, e) => { if (e.Control && e.Shift && e.KeyCode == WF.Keys.D) { e.Handled = true; Diagnose(f); } };
        }

        // White title bar whatever the Windows accent colour ("Show accent colour on title bars" painted it pink).
        // DWMWA_CAPTION_COLOR (35) exists on Windows 11 only; on Windows 10 the call just fails and the system colour stays.
        [System.Runtime.InteropServices.DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        static void WhiteTitleBar(WF.Form f)
        {
            EventHandler set = (s, e) => { try { int white = 0x00FFFFFF; DwmSetWindowAttribute(f.Handle, 35, ref white, 4); } catch { } };
            if (f.IsHandleCreated) set(f, EventArgs.Empty);
            f.HandleCreated += set;   // also when WinForms recreates the handle
        }

        // title bar icon = the ribbon icon of the tool the window belongs to; a missing file keeps the default icon
        static readonly Dictionary<string, string> toolIcons = new Dictionary<string, string> { { "BridgeWindow", "mcp" } };
        static readonly Dictionary<string, SD.Icon> iconCache = new Dictionary<string, SD.Icon>();
        static void WindowIcon(WF.Form f)
        {
            string name;
            if (!toolIcons.TryGetValue(f.GetType().Name, out name)) return;
            try
            {
                SD.Icon ic;
                if (!iconCache.TryGetValue(name, out ic))
                {
                    string file = Path.Combine(Path.Combine(Path.Combine(BridgeApp.Dir, "ui"), "icons"), name + ".png");
                    if (!File.Exists(file)) return;
                    using (var src = new SD.Bitmap(file))
                    using (var bmp = new SD.Bitmap(32, 32))
                    {
                        using (var g = SD.Graphics.FromImage(bmp))
                        {
                            g.InterpolationMode = SD.Drawing2D.InterpolationMode.HighQualityBicubic;
                            g.DrawImage(src, 0, 0, 32, 32);
                        }
                        ic = SD.Icon.FromHandle(bmp.GetHicon());   // kept for the whole session: one small icon per tool
                    }
                    iconCache[name] = ic;
                }
                f.Icon = ic; f.ShowIcon = true;
            }
            catch (Exception ex) { Log.Write("Window icon " + name + ": " + ex.Message); }
        }

        static void Diagnose(WF.Form f)
        {
            try
            {
                var sb = new StringBuilder("Diagnostics of \"" + f.Text + "\" " + f.ClientSize + "\r\n");
                var stack = new Stack<WF.Control>(); stack.Push(f);
                while (stack.Count > 0)
                {
                    var c = stack.Pop();
                    foreach (WF.Control k in c.Controls) stack.Push(k);
                    var lv = c as WF.ListView;
                    if (lv != null)
                        sb.Append("  ListView at " + lv.Bounds + " in " + (lv.Parent == null ? "-" : lv.Parent.GetType().Name + " " + lv.Parent.Bounds) + " visible " + lv.Visible +
                                  " enabled " + lv.Enabled + " handle " + lv.IsHandleCreated + " ownerDraw " + lv.OwnerDraw + " items " + lv.Items.Count +
                                  " top " + (lv.TopItem == null ? "null" : lv.TopItem.Index.ToString()) + " columns [" +
                                  string.Join(", ", lv.Columns.Cast<WF.ColumnHeader>().Select(h => h.Text + "=" + h.Width)) + "] children [" +
                                  string.Join(", ", lv.Controls.Cast<WF.Control>().Select(k => k.GetType().Name + " " + k.Bounds + (k.Visible ? " VISIBLE" : ""))) + "]\r\n");
                }
                string dir = Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "revit_mcp_bridge"), "ui_snapshots");
                Directory.CreateDirectory(dir);
                string png = Path.Combine(dir, "diagnose " + DateTime.Now.ToString("yyyy-MM-dd HHmmss") + ".png");
                using (var bmp = new SD.Bitmap(f.Width, f.Height)) { f.DrawToBitmap(bmp, new SD.Rectangle(0, 0, f.Width, f.Height)); bmp.Save(png); }
                sb.Append("  picture: " + png);
                Log.Write(sb.ToString());
                WF.MessageBox.Show(f, "Diagnostics written to the log.", f.Text);
            }
            catch (Exception ex) { Log.Write("Diagnostics failed: " + ex); }
        }

        // Field of the design system: filled box without a hard border. The rounded box is painted by the parent, so the text box keeps its
        // parent, anchors and code paths; only its own native border goes away.
        static readonly WeakMap<WF.TextBox, FieldBox> fields = new WeakMap<WF.TextBox, FieldBox>();
        class FieldBox { public int Height; public int Inset; }
        static void Field(WF.TextBox t)
        {
            var host = t.Parent;
            if (host == null || host is WF.ListView || t.Dock != WF.DockStyle.None || t.Width < 30) { t.BorderStyle = WF.BorderStyle.FixedSingle; t.BackColor = t.ReadOnly ? Page : Surface; return; }
            FieldBox fb; if (fields.TryGetValue(t, out fb)) return;
            int h0 = t.Height, inset = 6;
            t.BorderStyle = WF.BorderStyle.None; t.BackColor = Hover;
            fb = new FieldBox { Height = h0, Inset = inset }; fields[t] = fb;
            t.Left += inset; t.Width -= inset * 2;
            if (t.Multiline) { t.Top += 4; t.Height = h0 - 8; } else t.Top += Math.Max(0, (h0 - t.Height) / 2);
            Func<SD.Rectangle> box = () => t.Multiline ? new SD.Rectangle(t.Left - inset, t.Top - 4, t.Width + inset * 2, t.Height + 8)
                                                       : new SD.Rectangle(t.Left - inset, t.Top - Math.Max(0, (h0 - t.Height) / 2), t.Width + inset * 2, h0);
            EventHandler redraw = delegate { host.Invalidate(); };
            t.LocationChanged += redraw; t.SizeChanged += redraw; t.VisibleChanged += redraw;
            host.Paint += (s, e) =>
            {
                if (!t.Visible) return;
                var g = e.Graphics; var old = g.SmoothingMode; g.SmoothingMode = SD.Drawing2D.SmoothingMode.AntiAlias;
                var r = box();
                using (var gp = RoundRect(new SD.RectangleF(r.X, r.Y, r.Width - 1, r.Height - 1), 6)) using (var b = new SD.SolidBrush(Hover)) g.FillPath(b, gp);
                g.SmoothingMode = old;
            };
        }

        // Window header of the design system: the brand goes in the title bar, the tool name and its context on top of the window.
        // Everything that is not docked moves down by the header height, before the layout is scaled.
        public const int HeaderH = 46;
        static void Header(WF.Form f)
        {
            string raw = f.Text ?? "", name = raw, ctx = "";
            int cut = raw.IndexOf(" \u2013 "); if (cut > 0 && raw.Length > cut + 3) { name = raw.Substring(0, cut); ctx = raw.Substring(cut + 3); ctx = char.ToUpperInvariant(ctx[0]) + ctx.Substring(1); }
            var client = f.ClientSize; var min = f.MinimumSize;
            var anchors = new List<KeyValuePair<WF.Control, WF.AnchorStyles>>();
            foreach (WF.Control c in f.Controls)
                if (c.Dock == WF.DockStyle.None) { anchors.Add(new KeyValuePair<WF.Control, WF.AnchorStyles>(c, c.Anchor)); c.Anchor = WF.AnchorStyles.Top | WF.AnchorStyles.Left; c.Top += HeaderH; }
            f.ClientSize = new SD.Size(client.Width, client.Height + HeaderH);
            foreach (var kv in anchors) kv.Key.Anchor = kv.Value;
            if (!min.IsEmpty) f.MinimumSize = new SD.Size(min.Width, min.Height + HeaderH);
            var head = new WF.Panel { Dock = WF.DockStyle.Top, Height = HeaderH, BackColor = Page };
            var title = new WF.Label { Text = name, AutoSize = true, Location = new SD.Point(12, ctx == "" ? 12 : 5), ForeColor = Brand, Font = new SD.Font("Segoe UI Semibold", 13f) };
            head.Controls.Add(title);
            if (ctx != "") head.Controls.Add(new WF.Label { Text = ctx, AutoSize = true, Location = new SD.Point(13, 28), ForeColor = Text2, Font = new SD.Font("Segoe UI", 8.25f) });
            f.Controls.Add(head); head.SendToBack();
            f.Text = "Revit MCP \u00B7 " + name;
        }

        // ---------- readability: forms are laid out for Segoe UI 9 pt (12 px); shown at 10.5 pt (14 px, Fluent body) ----------
        public const float DesignPx = 12f, BodyPx = 14f;
        static readonly System.Reflection.MethodInfo shouldSerializeFont =
            typeof(WF.Control).GetMethod("ShouldSerializeFont", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

        // font of a design size scaled to a whole number of pixels (fractional sizes render jagged)
        static SD.Font ScaledFont(SD.Font f)
        {
            float px = (float)Math.Round(f.SizeInPoints / 0.75f * BodyPx / DesignPx);
            return new SD.Font(MapFamily(f.FontFamily.Name), px * 0.75f, f.Style);
        }

        static void ScaleUp(WF.Form f)
        {
            float dpi = 96f;
            try { using (var g = SD.Graphics.FromHwnd(IntPtr.Zero)) dpi = g.DpiX; } catch { }
            float k = BodyPx / DesignPx * dpi / 96f;     // layout factor (fonts in points follow the DPI by themselves)
#pragma warning disable 618
            f.AutoScale = false;                          // no legacy auto-scale on Load (it moved controls out of view)
#pragma warning restore 618
            f.AutoScaleMode = WF.AutoScaleMode.None;
            // explicit fonts first (inherited ones follow the form font)
            Action<WF.Control> fonts = null;
            fonts = c =>
            {
                foreach (WF.Control k2 in c.Controls)
                {
                    if ((bool)shouldSerializeFont.Invoke(k2, null)) k2.Font = ScaledFont(k2.Font);
                    if (k2.HasChildren) fonts(k2);
                }
            };
            fonts(f);
            f.Font = ScaledFont(f.Font);
            var client = f.ClientSize; var min = f.MinimumSize;
            // freeze the form-level anchors so resizing the window does not move the already scaled controls twice
            var anchors = new List<KeyValuePair<WF.Control, WF.AnchorStyles>>();
            foreach (WF.Control c in f.Controls)
                if (c.Dock == WF.DockStyle.None) { anchors.Add(new KeyValuePair<WF.Control, WF.AnchorStyles>(c, c.Anchor)); c.Anchor = WF.AnchorStyles.Top | WF.AnchorStyles.Left; }
            f.Scale(new SD.SizeF(k, k));
            f.ClientSize = new SD.Size((int)Math.Round(client.Width * k), (int)Math.Round(client.Height * k));
            foreach (var kv in anchors) kv.Key.Anchor = kv.Value;
            if (!min.IsEmpty) f.MinimumSize = new SD.Size((int)Math.Round(min.Width * k), (int)Math.Round(min.Height * k));
            Action<WF.Control> cols = null;
            cols = c =>
            {
                foreach (WF.Control k2 in c.Controls)
                {
                    var lv = k2 as WF.ListView;
                    if (lv != null) foreach (WF.ColumnHeader h in lv.Columns) h.Width = (int)Math.Round(h.Width * k);
                    if (k2.HasChildren) cols(k2);
                }
            };
            cols(f);
            RowHeight = (int)Math.Round(28 * k);
        }
        public static int RowHeight = 28;

        // Controls added to a TabPage before it has its real size (it starts ~200x100) get wrong anchor distances:
        // bottom-anchored ones end up far below the visible area. Freeze them before scaling; after scaling remember
        // the tab size, and on Load shift them by how much the tab grew and re-apply the anchors.
        class FrozenTab { public WF.TabControl Tab; public List<KeyValuePair<WF.Control, WF.AnchorStyles>> Saved = new List<KeyValuePair<WF.Control, WF.AnchorStyles>>(); }

        static List<FrozenTab> FreezeTabAnchors(WF.Form f)
        {
            var res = new List<FrozenTab>();
            Action<WF.Control> find = null;
            find = c => { foreach (WF.Control k in c.Controls) { if (k is WF.TabControl) res.Add(new FrozenTab { Tab = (WF.TabControl)k }); find(k); } };
            find(f);
            foreach (var ft in res)
                foreach (WF.TabPage p in ft.Tab.TabPages)
                    foreach (WF.Control c in p.Controls)
                        if (c.Dock == WF.DockStyle.None) { ft.Saved.Add(new KeyValuePair<WF.Control, WF.AnchorStyles>(c, c.Anchor)); c.Anchor = WF.AnchorStyles.Top | WF.AnchorStyles.Left; }
            return res;
        }

        static void ReleaseTabAnchors(WF.Form f, List<FrozenTab> tabs)
        {
            foreach (var ft0 in tabs)
            {
                var ft = ft0; var tab = ft.Tab; var designed = tab.Size; var saved = ft.Saved;
                f.Load += delegate
                {
                    int dx = tab.Width - designed.Width, dy = tab.Height - designed.Height;
                    foreach (var kv in saved)
                    {
                        var c = kv.Key; var a = kv.Value;
                        bool L = (a & WF.AnchorStyles.Left) != 0, R = (a & WF.AnchorStyles.Right) != 0, T = (a & WF.AnchorStyles.Top) != 0, B = (a & WF.AnchorStyles.Bottom) != 0;
                        if (R && L) c.Width += dx; else if (R) c.Left += dx;
                        if (B && T) c.Height += dy; else if (B) c.Top += dy;
                        c.Anchor = a;
                    }
                };
            }
        }

        // grow the window if a control lies outside the client area (layouts were written for Size, not ClientSize)
        static void FitClient(WF.Form f)
        {
            int needW = f.ClientSize.Width, needH = f.ClientSize.Height;
            foreach (WF.Control c in f.Controls)
            {
                if (c.Dock != WF.DockStyle.None || !c.Visible && c.Width == 0) continue;
                needW = Math.Max(needW, c.Right + 12); needH = Math.Max(needH, c.Bottom + 12);
            }
            if (needW == f.ClientSize.Width && needH == f.ClientSize.Height) return;
            var anchors = new Dictionary<WF.Control, WF.AnchorStyles>();
            foreach (WF.Control c in f.Controls) if (c.Dock == WF.DockStyle.None) { anchors[c] = c.Anchor; c.Anchor = WF.AnchorStyles.Top | WF.AnchorStyles.Left; }
            f.ClientSize = new SD.Size(needW, needH);
            foreach (var kv in anchors) kv.Key.Anchor = kv.Value;   // anchors re-measured from the new size
            var wa = WF.Screen.FromPoint(WF.Cursor.Position).WorkingArea;
            if (f.Height > wa.Height) f.Height = wa.Height;
        }

        static void StyleTree(WF.Control.ControlCollection cs)
        {
            foreach (WF.Control c in cs)
            {
                // Revit turns on GDI+ "compatible" text rendering: force normal GDI/ClearType text (sharper)
                if (c is WF.ButtonBase) ((WF.ButtonBase)c).UseCompatibleTextRendering = false;
                if (c is WF.Label) ((WF.Label)c).UseCompatibleTextRendering = false;
                if (c is WF.Label && ((WF.Label)c).BorderStyle == WF.BorderStyle.FixedSingle) SoftBox((WF.Label)c);
                if (c is WF.Button) Secondary((WF.Button)c);
                else if (c is WF.TextBox) Field((WF.TextBox)c);
                else if (c is WF.ComboBox) ((WF.ComboBox)c).FlatStyle = WF.FlatStyle.System;   // native Windows 11 box: visible border + chevron
                else if (c is WF.CheckBox) ((WF.CheckBox)c).FlatStyle = WF.FlatStyle.System;
                else if (c is WF.RadioButton) ((WF.RadioButton)c).FlatStyle = WF.FlatStyle.System;
                else if (c is WF.ListView) Table((WF.ListView)c);
                else if (c is WF.NumericUpDown) c.BackColor = Hover;
                else if (c is WF.TabControl) { foreach (WF.TabPage p in ((WF.TabControl)c).TabPages) { p.BackColor = Page; p.UseVisualStyleBackColor = false; } }
                else if (c is WF.CheckedListBox || c is WF.ListBox) { c.BackColor = Surface; ((WF.ListControl)c).Font = Body; }
                if (c.HasChildren) StyleTree(c.Controls);
            }
        }

        // buttons of the design system (22 Oct 2026): rounded (8 px), Secondary = Outline (primary border + text), Primary = Filled,
        // Danger = Filled red, disabled = Grey-200 fill + Grey-400 text. WinForms flat buttons cannot round their corners, so the whole
        // button is painted again on top of the flat one (Paint), with hover / pressed states.
        enum BtnKind { Secondary, Primary, Danger, Dropdown }
        class BtnState { public BtnKind Kind; public bool Hover, Down; }
        static readonly WeakMap<WF.Button, BtnState> buttons = new WeakMap<WF.Button, BtnState>();

        static void RoundButton(WF.Button b, BtnKind kind)
        {
            b.FlatStyle = WF.FlatStyle.Flat; b.UseVisualStyleBackColor = false; b.FlatAppearance.BorderSize = 0; b.Cursor = WF.Cursors.Hand;
            b.Font = kind == BtnKind.Dropdown ? Body : Strong;
            BtnState st;
            if (!buttons.TryGetValue(b, out st))
            {
                st = new BtnState(); buttons[b] = st;
                b.MouseEnter += delegate { st.Hover = true; b.Invalidate(); };
                b.MouseLeave += delegate { st.Hover = false; st.Down = false; b.Invalidate(); };
                b.MouseDown += (s, e) => { if (e.Button == WF.MouseButtons.Left) { st.Down = true; b.Invalidate(); } };
                b.MouseUp += delegate { st.Down = false; b.Invalidate(); };
                b.EnabledChanged += delegate { b.Invalidate(); };
                b.Paint += (s, e) => PaintButton(b, st, e.Graphics);
            }
            st.Kind = kind;
            // flat colours underneath (seen only for an instant before the custom paint)
            b.BackColor = kind == BtnKind.Secondary || kind == BtnKind.Dropdown ? Surface : kind == BtnKind.Primary ? Brand : DangerColor;
            b.ForeColor = kind == BtnKind.Secondary || kind == BtnKind.Dropdown ? Text : SD.Color.White;
            b.FlatAppearance.MouseOverBackColor = b.BackColor; b.FlatAppearance.MouseDownBackColor = b.BackColor;
            b.Invalidate();
        }

        static SD.Color ParentBack(WF.Control c)
        {
            for (var p = c.Parent; p != null; p = p.Parent) if (p.BackColor.A == 255) return p.BackColor;
            return Page;
        }

        static void PaintButton(WF.Button b, BtnState st, SD.Graphics g)
        {
            bool en = b.Enabled;
            SD.Color fill, border, fore;
            if (!en) { fill = Disabled; border = Disabled; fore = DisabledText; }
            else if (st.Kind == BtnKind.Primary) { fill = st.Down ? BrandPress : st.Hover ? BrandHover : Brand; border = fill; fore = SD.Color.White; }
            else if (st.Kind == BtnKind.Danger) { fill = st.Down || st.Hover ? DangerHover : DangerColor; border = fill; fore = SD.Color.White; }
            else if (st.Kind == BtnKind.Dropdown) { fill = st.Down ? Hover : Surface; border = st.Hover || st.Down ? DisabledText : BorderStrong; fore = Text; }
            else { fill = st.Down || st.Hover ? Hover : Surface; border = BorderStrong; fore = Text; }
            g.Clear(ParentBack(b));
            var old = g.SmoothingMode; g.SmoothingMode = SD.Drawing2D.SmoothingMode.AntiAlias;
            using (var path = RoundRect(new SD.RectangleF(0.5f, 0.5f, b.Width - 1f, b.Height - 1f), 6))
            {
                using (var br = new SD.SolidBrush(fill)) g.FillPath(br, path);
                using (var p = new SD.Pen(border, 1f)) g.DrawPath(p, path);
            }
            if (en && b.Focused)            // keyboard focus: soft primary ring inside the border
                using (var path = RoundRect(new SD.RectangleF(3f, 3f, b.Width - 6f, b.Height - 6f), 4))
                using (var p = new SD.Pen(st.Kind == BtnKind.Secondary ? Brand : SD.Color.FromArgb(160, 255, 255, 255), 1.5f)) g.DrawPath(p, path);
            if (st.Kind == BtnKind.Dropdown)
            {
                // text on the left (without the "▾" of the caption) + chevron on the right
                int cx = b.Width - 16, cy = b.Height / 2;
                using (var p = new SD.Pen(en ? Text2 : DisabledText, 1.5f) { StartCap = SD.Drawing2D.LineCap.Round, EndCap = SD.Drawing2D.LineCap.Round })
                    g.DrawLines(p, new[] { new SD.PointF(cx - 4, cy - 2), new SD.PointF(cx, cy + 2), new SD.PointF(cx + 4, cy - 2) });
                g.SmoothingMode = old;
                WF.TextRenderer.DrawText(g, b.Text.TrimEnd(' ', '▾'), b.Font, new SD.Rectangle(10, 0, b.Width - 34, b.Height), fore,
                    WF.TextFormatFlags.Left | WF.TextFormatFlags.VerticalCenter | WF.TextFormatFlags.EndEllipsis | WF.TextFormatFlags.NoPrefix);
                return;
            }
            g.SmoothingMode = old;
            WF.TextRenderer.DrawText(g, b.Text, b.Font, new SD.Rectangle(4, 0, b.Width - 8, b.Height), fore,
                WF.TextFormatFlags.HorizontalCenter | WF.TextFormatFlags.VerticalCenter | WF.TextFormatFlags.EndEllipsis | WF.TextFormatFlags.HidePrefix);
        }

        // rounded rectangle path (anti-aliased drawing)
        public static SD.Drawing2D.GraphicsPath RoundRect(SD.RectangleF r, float rad)
        {
            var gp = new SD.Drawing2D.GraphicsPath(); float d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
            gp.AddArc(r.X, r.Y, d, d, 180, 90); gp.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            gp.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); gp.AddArc(r.X, r.Bottom - d, d, d, 90, 90); gp.CloseFigure();
            return gp;
        }

        public static void Secondary(WF.Button b) { RoundButton(b, BtnKind.Secondary); }
        public static void Primary(WF.Button b) { RoundButton(b, BtnKind.Primary); }
        public static void Danger(WF.Button b) { RoundButton(b, BtnKind.Danger); }

        // boxed label (summaries) -> white card with a light border and inner padding instead of the dark 3D frame
        public static void SoftBox(WF.Label l)
        {
            l.BorderStyle = WF.BorderStyle.None; l.BackColor = Surface; l.ForeColor = Text; l.Padding = new WF.Padding(8, 6, 8, 6);
            l.Paint += delegate(object s, WF.PaintEventArgs e) { using (var p = new SD.Pen(Border)) e.Graphics.DrawRectangle(p, 0, 0, l.Width - 1, l.Height - 1); };
        }

        // banner = Alert (Outline) of the design system: tint 50, 1.5 px border 500, radius 8, icon on the left, dark text
        public static WF.Label Banner(string text, int width, bool danger)
        {
            var l = new WF.Label
            {
                Text = text, Location = new SD.Point(12, 8), Size = new SD.Size(width, 28), TextAlign = SD.ContentAlignment.MiddleLeft,
                Font = new SD.Font("Segoe UI", 9f),   // design size, scaled by Apply
                Anchor = WF.AnchorStyles.Top | WF.AnchorStyles.Left | WF.AnchorStyles.Right
            };
            Alert(l, danger ? AlertKind.Error : AlertKind.Warning);
            return l;
        }

        public enum AlertKind { Info, Warning, Error, Danger }   // Danger = filled red header (Alert Error, Filled), square corners
        public static void Alert(WF.Label l, AlertKind kind)
        {
            SD.Color back, line;
            if (kind == AlertKind.Info) { back = Surface; line = Blue.Back; }
            else if (kind == AlertKind.Warning) { back = Surface; line = Amber.Back; }
            else if (kind == AlertKind.Error) { back = Surface; line = DangerColor; }
            else { back = DangerColor; line = SD.Color.White; }
            bool filled = kind == AlertKind.Danger;
            l.BackColor = back; l.ForeColor = filled ? SD.Color.White : Text; l.Text = (l.Text ?? "").TrimStart(' ', '⚠').TrimStart();
            l.Padding = new WF.Padding(34, 0, 8, 0); l.AutoEllipsis = true;
            Action shape = () => { if (!filled && l.Width > 16 && l.Height > 16) using (var gp = RoundRect(new SD.RectangleF(0, 0, l.Width, l.Height), 8)) l.Region = new SD.Region(gp); };
            l.SizeChanged += delegate { shape(); l.Invalidate(); };
            l.Paint += delegate(object s, WF.PaintEventArgs e)
            {
                var g = e.Graphics; var old = g.SmoothingMode; g.SmoothingMode = SD.Drawing2D.SmoothingMode.AntiAlias;
                if (!filled) using (var gp = RoundRect(new SD.RectangleF(0.75f, 0.75f, l.Width - 1.5f, l.Height - 1.5f), 8)) using (var p = new SD.Pen(line, 1.5f)) g.DrawPath(p, gp);
                AlertIcon(g, kind, new SD.RectangleF(10, (l.Height - 18) / 2f, 18, 18), line);
                g.SmoothingMode = old;
            };
            shape();
        }

        // info = circle with "i"; warning / error = triangle with "!" (lines of the design system's icons, 1.5 px)
        static void AlertIcon(SD.Graphics g, AlertKind kind, SD.RectangleF r, SD.Color c)
        {
            using (var p = new SD.Pen(c, 1.5f) { StartCap = SD.Drawing2D.LineCap.Round, EndCap = SD.Drawing2D.LineCap.Round, LineJoin = SD.Drawing2D.LineJoin.Round })
            using (var b = new SD.SolidBrush(c))
            {
                float cx = r.X + r.Width / 2, s = r.Width / 20f;
                if (kind == AlertKind.Info)
                {
                    g.DrawEllipse(p, r.X + 1.5f * s, r.Y + 1.5f * s, 17 * s, 17 * s);
                    g.DrawLine(p, cx, r.Y + 9 * s, cx, r.Y + 14 * s);
                    g.FillEllipse(b, cx - 0.9f * s, r.Y + 5.3f * s, 1.8f * s, 1.8f * s);
                }
                else
                {
                    g.DrawPolygon(p, new[] { new SD.PointF(cx, r.Y + 2.5f * s), new SD.PointF(r.X + 18 * s, r.Y + 17 * s), new SD.PointF(r.X + 2 * s, r.Y + 17 * s) });
                    g.DrawLine(p, cx, r.Y + 8 * s, cx, r.Y + 12.5f * s);
                    g.FillEllipse(b, cx - 0.9f * s, r.Y + 13.7f * s, 1.8f * s, 1.8f * s);
                }
            }
        }

        // ---------- tables: owner-drawn ListView (taller rows, no grid, soft header, pills in the status column) ----------
        static readonly WeakMap<WF.ListView, int> pillColumn = new WeakMap<WF.ListView, int>();

        // tables have no native black border: the parent paints a soft rounded frame around them
        static readonly WeakMap<WF.ListView, object> framed = new WeakMap<WF.ListView, object>();
        static void TableFrame(WF.ListView lv)
        {
            lv.BorderStyle = WF.BorderStyle.None;
            var host = lv.Parent; object seen;
            if (host == null || lv.Dock != WF.DockStyle.None || framed.TryGetValue(lv, out seen)) return;
            framed[lv] = lv;
            EventHandler redraw = delegate { host.Invalidate(); };
            lv.LocationChanged += redraw; lv.SizeChanged += redraw; lv.VisibleChanged += redraw;
            host.Paint += (s, e) =>
            {
                if (!lv.Visible) return;
                var g = e.Graphics; var old = g.SmoothingMode; g.SmoothingMode = SD.Drawing2D.SmoothingMode.AntiAlias;
                using (var gp = RoundRect(new SD.RectangleF(lv.Left - 2, lv.Top - 2, lv.Width + 3, lv.Height + 3), 6)) using (var p = new SD.Pen(Border)) g.DrawPath(p, gp);
                g.SmoothingMode = old;
            };
        }

        // summary tile of the design system: a figure with its caption; returns the label of the figure
        public static WF.Label Tile(WF.Control parent, SD.Rectangle r, string caption)
        {
            var p = new WF.Panel { Bounds = r, BackColor = Surface }; RoundBox(p, Border);
            var v = new WF.Label { Text = "\u2014", AutoSize = true, Location = new SD.Point(9, 4), ForeColor = Text, Font = new SD.Font("Segoe UI Semibold", 14f) };
            p.Controls.Add(v);
            p.Controls.Add(new WF.Label { Text = caption, AutoSize = true, Location = new SD.Point(10, 33), ForeColor = Text2, Font = new SD.Font("Segoe UI", 8.25f) });
            parent.Controls.Add(p);
            return v;
        }

        public static void Table(WF.ListView lv)
        {
            TableFrame(lv); lv.GridLines = false; lv.BackColor = Surface; lv.ForeColor = Text; lv.Font = Body; lv.FullRowSelect = true;
            if (lv.SmallImageList == null) lv.SmallImageList = new WF.ImageList { ImageSize = new SD.Size(1, RowHeight) };   // row height
            Proportional(lv);
            CellTips(lv);
            if (lv.CheckBoxes || lv.OwnerDraw) return;                                                              // keep native drawing for checkbox lists
            lv.OwnerDraw = true;
            lv.DrawColumnHeader += delegate(object s, WF.DrawListViewColumnHeaderEventArgs e)
            {
                try { DrawHeader(e); } catch (Exception ex) { PaintFailed(lv, ex); e.DrawDefault = true; }
            };
            lv.DrawItem += delegate(object s, WF.DrawListViewItemEventArgs e) { e.DrawDefault = false; };
            lv.DrawSubItem += delegate(object s, WF.DrawListViewSubItemEventArgs e)
            {
                // an error while drawing one cell must not leave the whole table blank (15 Oct 2026: Import simple showed an empty list)
                try { DrawCell(lv, e); } catch (Exception ex) { PaintFailed(lv, ex); e.DrawDefault = true; }
            };
        }

        static readonly HashSet<string> paintErrors = new HashSet<string>();
        static void PaintFailed(WF.ListView lv, Exception ex)
        {
            string key = (lv.Name ?? "") + lv.Columns.Count + ex.GetType().Name + ex.Message;
            lock (paintErrors) { if (!paintErrors.Add(key)) return; }
            Log.Write("Table paint error (" + lv.Columns.Count + " columns, " + lv.Items.Count + " rows): " + ex);
        }

        static void DrawHeader(WF.DrawListViewColumnHeaderEventArgs e)
        {
            {
                using (var b = new SD.SolidBrush(Page)) e.Graphics.FillRectangle(b, e.Bounds);      // header = Grey-50 band
                using (var p = new SD.Pen(Border)) e.Graphics.DrawLine(p, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
                var r = new SD.Rectangle(e.Bounds.X + 8, e.Bounds.Y, e.Bounds.Width - 10, e.Bounds.Height);
                WF.TextRenderer.DrawText(e.Graphics, e.Header.Text, Small, r, Text2, WF.TextFormatFlags.VerticalCenter | WF.TextFormatFlags.Left | WF.TextFormatFlags.EndEllipsis);
            }
        }

        static void DrawCell(WF.ListView lv, WF.DrawListViewSubItemEventArgs e)
        {
            {
                // rows changed since the last fit -> fit the columns again (status pills, headers), once
                int last;
                if (!rowCounts.TryGetValue(lv, out last) || last != lv.Items.Count) { rowCounts[lv] = lv.Items.Count; lv.BeginInvoke(new Action(() => FitColumns(lv))); }
                var g = e.Graphics;
                var bg = e.Item.Selected ? Selected : Surface;
                using (var b = new SD.SolidBrush(bg)) g.FillRectangle(b, e.Bounds);
                using (var p = new SD.Pen(Hover)) g.DrawLine(p, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
                int pc;
                string txt = e.SubItem.Text;
                Func<WF.DrawListViewSubItemEventArgs, bool> custom;
                if (CellPainter.TryGetValue(lv, out custom) && custom(e)) return;
                if (pillColumn.TryGetValue(lv, out pc) && e.ColumnIndex == pc && !string.IsNullOrEmpty(txt))
                    DrawPill(g, txt, PillFor(txt), new SD.Rectangle(e.Bounds.X + 6, e.Bounds.Y, e.Bounds.Width - 8, e.Bounds.Height));
                else
                {
                    var r = new SD.Rectangle(e.Bounds.X + 8, e.Bounds.Y, e.Bounds.Width - 10, e.Bounds.Height);
                    var fc = e.Item.ForeColor == SD.Color.Empty || e.Item.ForeColor == lv.ForeColor ? Text : e.Item.ForeColor;
                    WF.TextRenderer.DrawText(g, txt, Body, r, fc, WF.TextFormatFlags.VerticalCenter | WF.TextFormatFlags.Left | WF.TextFormatFlags.EndEllipsis | WF.TextFormatFlags.NoPrefix);
                }
            }
        }

        // the last column takes the remaining width (long reasons/details are not cut while there is room)
        // columns follow the window: the designed widths are weights; the table width is shared in that proportion.
        // A column the user drags becomes the new weight (until the window is closed).
        static readonly WeakMap<WF.ListView, double[]> colWeights = new WeakMap<WF.ListView, double[]>();
        static readonly WeakMap<WF.ListView, int> rowCounts = new WeakMap<WF.ListView, int>();
        static bool sizing;
        static void Proportional(WF.ListView lv)
        {
            if (lv.Columns.Count == 0 || lv.View != WF.View.Details) return;
            colWeights[lv] = lv.Columns.Cast<WF.ColumnHeader>().Select(c => (double)Math.Max(20, c.Width)).ToArray();
            lv.ClientSizeChanged += delegate { FitColumns(lv); };
            lv.Resize += delegate { FitColumns(lv); };
            lv.HandleCreated += delegate { FitColumns(lv); };
            var form = lv.FindForm();
            if (form != null) { form.Shown += delegate { FitColumns(lv); }; form.ResizeEnd += delegate { FitColumns(lv); }; }
            lv.ColumnWidthChanged += (s, e) => { if (!sizing) colWeights[lv] = lv.Columns.Cast<WF.ColumnHeader>().Select(c => (double)Math.Max(20, c.Width)).ToArray(); };
            lv.Disposed += delegate { colWeights.Remove(lv); };
            FitColumns(lv);
        }

        // runs from resize / paint events: an exception here was an unhandled-exception dialog over the tool (Rebuild on P4, 9 Nov 2026,
        // NullReferenceException: null rows during WmCreate, see FitColumnsCore). Any other failure: the columns keep their widths and the
        // full trace (with line) goes to the log, once.
        static bool fitLogged;
        static void FitColumns(WF.ListView lv)
        {
            try { FitColumnsCore(lv); }
            catch (Exception ex)
            {
                if (fitLogged) return;
                fitLogged = true;
                string where = "?"; try { var f = lv.FindForm(); where = (f != null ? f.Text : "") + " / " + lv.Name + " (" + lv.Columns.Count + " columns, " + lv.Items.Count + " rows)"; } catch { }
                Log.Write("Column fit failed in " + where + ": " + ex);
            }
        }

        static void FitColumnsCore(WF.ListView lv)
        {
            double[] w;
            if (sizing || !colWeights.TryGetValue(lv, out w) || w.Length != lv.Columns.Count) return;
            int avail = lv.ClientSize.Width - 2 - (IsVScrollVisible(lv) ? 0 : WF.SystemInformation.VerticalScrollBarWidth);   // room for a scrollbar that may appear later
            if (avail < 120) return;
            double tot = w.Sum();
            // a header is never cut: minimum width = header text + padding; the rest is shared in proportion
            var min = lv.Columns.Cast<WF.ColumnHeader>().Select(c => c.Text == "" ? 24 : WF.TextRenderer.MeasureText(c.Text, Small).Width + 22).ToArray();
            // the status column fits its longest pill
            int pc;
            // (each distinct status measured once: a few values over thousands of rows; this runs on every resize)
            if (pillColumn.TryGetValue(lv, out pc) && pc < min.Length)
            {
                var texts = new HashSet<string>();
                // while Windows (re)creates the list (WmCreate) .NET Framework can hand back null rows of a filled list (Rebuild on P4,
                // 9 Nov 2026: NullReferenceException here): those rows are skipped, the next fit measures them
                foreach (WF.ListViewItem it in lv.Items)
                    if (it != null && pc < it.SubItems.Count && texts.Add(it.SubItems[pc].Text))
                        min[pc] = Math.Max(min[pc], WF.TextRenderer.MeasureText(PillLabel(it.SubItems[pc].Text), Small).Width + 34);
            }
            int extra = 0; double totFree = 0;
            for (int i = 0; i < w.Length; i++) { int pw = (int)Math.Floor(w[i] * avail / tot); if (pw < min[i]) extra += min[i] - pw; else totFree += w[i]; }
            sizing = true;
            try
            {
                for (int i = 0; i < w.Length; i++)
                {
                    int pw = (int)Math.Floor(w[i] * avail / tot);
                    int nw = pw < min[i] ? min[i] : Math.Max(min[i], pw - (totFree > 0 ? (int)Math.Ceiling(extra * w[i] / totFree) : 0));
                    if (lv.Columns[i].Width != nw) lv.Columns[i].Width = nw;
                }
            }
            finally { sizing = false; }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
        static bool IsVScrollVisible(WF.Control c) { return c.IsHandleCreated && (GetWindowLong(c.Handle, -16) & 0x00200000) != 0; }

        // after a window has done its job (model changed, file written): its exit button (CancelButton) says Done instead of
        // Close / Cancel, so it does not look like leaving would undo what was done (user, 19 Oct 2026)
        public static void MarkDone(WF.Form f)
        {
            var b = f.CancelButton as WF.Button;
            if (b != null) b.Text = "Done";
        }

        // grey placeholder text inside an empty text box (EM_SETCUEBANNER; kept while the box has focus)
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, string l);
        public static void Cue(WF.TextBox t, string text)
        {
            if (t.IsHandleCreated) SendMessage(t.Handle, 0x1501, (IntPtr)1, text);
            t.HandleCreated += delegate { SendMessage(t.Handle, 0x1501, (IntPtr)1, text); };
        }

        // hover a cut-off cell -> tooltip with the full text
        static void CellTips(WF.ListView lv)
        {
            var tip = new WF.ToolTip { InitialDelay = 400, ReshowDelay = 100, AutoPopDelay = 15000 };
            string shown = null;
            lv.MouseMove += (s, e) =>
            {
                var h = lv.HitTest(e.Location); string t = null;
                if (h.Item != null && h.SubItem != null)
                {
                    var txt = h.SubItem.Text;
                    if (!string.IsNullOrEmpty(txt) && WF.TextRenderer.MeasureText(txt, Body).Width > h.SubItem.Bounds.Width - 14) t = txt;
                }
                if (t == shown) return;
                shown = t;
                if (t == null) tip.Hide(lv); else tip.Show(t, lv, e.X + 12, e.Y + 18, 15000);
            };
            lv.MouseLeave += delegate { shown = null; tip.Hide(lv); };
        }

        // mark the column of a table that shows status pills
        public static void Pills(WF.ListView lv, int column) { pillColumn[lv] = column; lv.Invalidate(); }

        // per-table custom cell painter (after the row background is drawn); return true when the cell was handled
        public static readonly WeakMap<WF.ListView, Func<WF.DrawListViewSubItemEventArgs, bool>> CellPainter =
            new WeakMap<WF.ListView, Func<WF.DrawListViewSubItemEventArgs, bool>>();

        // dropdown-looking cell: soft box, text, chevron. highlight = pending change (brand border)
        public static void DrawDropCell(SD.Graphics g, SD.Rectangle cell, string text, bool placeholder, bool highlight)
        {
            var r = new SD.Rectangle(cell.X + 4, cell.Y + 4, cell.Width - 8, cell.Height - 9);
            using (var b = new SD.SolidBrush(Surface)) g.FillRectangle(b, r);
            using (var p = new SD.Pen(highlight ? Brand : BorderStrong)) g.DrawRectangle(p, r);
            var tr = new SD.Rectangle(r.X + 6, r.Y, r.Width - 26, r.Height);
            WF.TextRenderer.DrawText(g, text, highlight ? Strong : Body, tr, placeholder ? Text2 : Text,
                WF.TextFormatFlags.VerticalCenter | WF.TextFormatFlags.Left | WF.TextFormatFlags.EndEllipsis | WF.TextFormatFlags.NoPrefix);
            int cx = r.Right - 12, cy = r.Y + r.Height / 2;
            var old = g.SmoothingMode; g.SmoothingMode = SD.Drawing2D.SmoothingMode.AntiAlias;
            using (var b = new SD.SolidBrush(Text2)) g.FillPolygon(b, new[] { new SD.PointF(cx - 4, cy - 2), new SD.PointF(cx + 4, cy - 2), new SD.PointF(cx, cy + 3) });
            g.SmoothingMode = old;
        }

        // small rounded button drawn inside a cell (primary = brand fill, else brand outline)
        public static void DrawCellButton(SD.Graphics g, SD.Rectangle r, string text, bool primary)
        {
            var old = g.SmoothingMode; g.SmoothingMode = SD.Drawing2D.SmoothingMode.AntiAlias;
            using (var path = new SD.Drawing2D.GraphicsPath())
            {
                int d = 8;
                path.AddArc(r.X, r.Y, d, d, 180, 90); path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); path.AddArc(r.X, r.Bottom - d, d, d, 90, 90); path.CloseFigure();
                using (var b = new SD.SolidBrush(primary ? Brand : Surface)) g.FillPath(b, path);
                using (var p = new SD.Pen(Brand)) g.DrawPath(p, path);            // outline / filled, as the window buttons
            }
            g.SmoothingMode = old;
            WF.TextRenderer.DrawText(g, text, Strong, r, primary ? SD.Color.White : Brand,
                WF.TextFormatFlags.VerticalCenter | WF.TextFormatFlags.HorizontalCenter | WF.TextFormatFlags.NoPrefix);
        }

        // pill label in sentence case (Fluent): "MISSING LENGTH" -> "Missing length"; OK / acronyms stay; the data (and its comparisons) keep the original text
        public static string PillLabel(string s)
        {
            if (string.IsNullOrEmpty(s) || s.Length <= 3) return s;                 // OK, NEW…
            var words = s.Split(' ');
            for (int i = 0; i < words.Length; i++)
            {
                var w = words[i];
                bool acronym = w.Length <= 3 && w.ToUpperInvariant() == w && w.Any(char.IsLetter) && i > 0;   // LF, KV…
                if (acronym) continue;
                w = w.ToLowerInvariant();
                words[i] = i == 0 && w.Length > 0 ? char.ToUpperInvariant(w[0]) + w.Substring(1) : w;
            }
            return string.Join(" ", words);
        }

        // text inside an empty table (e.g. "Press Scan to …"); drawn after the native paint while the table has no rows
        class EmptyPainter : WF.NativeWindow
        {
            readonly WF.ListView lv; public string Text;
            public EmptyPainter(WF.ListView l, string t) { lv = l; Text = t; if (l.IsHandleCreated) AssignHandle(l.Handle); l.HandleCreated += delegate { AssignHandle(l.Handle); }; l.HandleDestroyed += delegate { ReleaseHandle(); }; }
            protected override void WndProc(ref WF.Message m)
            {
                base.WndProc(ref m);
                if (m.Msg != 0x000F || lv.Items.Count > 0 || string.IsNullOrEmpty(Text)) return;   // WM_PAINT
                using (var g = lv.CreateGraphics())
                {
                    var r = new SD.Rectangle(0, 40, lv.ClientSize.Width, Math.Max(40, lv.ClientSize.Height - 60));
                    WF.TextRenderer.DrawText(g, Text, Body, r, Text2, WF.TextFormatFlags.HorizontalCenter | WF.TextFormatFlags.Top | WF.TextFormatFlags.WordBreak | WF.TextFormatFlags.NoPrefix);
                }
            }
        }
        static readonly WeakMap<WF.ListView, EmptyPainter> empties = new WeakMap<WF.ListView, EmptyPainter>();
        public static void EmptyText(WF.ListView lv, string text)
        {
            EmptyPainter ep;
            if (empties.TryGetValue(lv, out ep)) ep.Text = text; else { empties[lv] = new EmptyPainter(lv, text); lv.Disposed += delegate { empties.Remove(lv); }; }
            lv.Invalidate();
        }

        public static void DrawPill(SD.Graphics g, string text, Pill p, SD.Rectangle cell)
        {
            text = PillLabel(text);
            var sz = WF.TextRenderer.MeasureText(g, text, Small, new SD.Size(int.MaxValue, int.MaxValue), WF.TextFormatFlags.NoPadding);
            int h = 22, w = Math.Min(cell.Width - 2, sz.Width + 20);
            var r = new SD.Rectangle(cell.X, cell.Y + (cell.Height - h) / 2, w, h);
            var old = g.SmoothingMode; g.SmoothingMode = SD.Drawing2D.SmoothingMode.AntiAlias;
            using (var path = RoundRect(new SD.RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), 4))   // solid chip, radius-sm
            {
                using (var b = new SD.SolidBrush(p.Back)) g.FillPath(b, path);
                using (var pen = new SD.Pen(p.Border)) g.DrawPath(pen, path);
            }
            g.SmoothingMode = old;
            WF.TextRenderer.DrawText(g, text, Small, r, p.Fore, WF.TextFormatFlags.VerticalCenter | WF.TextFormatFlags.HorizontalCenter | WF.TextFormatFlags.EndEllipsis | WF.TextFormatFlags.NoPrefix);
        }
    }
}
