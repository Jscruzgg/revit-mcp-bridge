// Revit MCP Bridge - local MCP server inside Revit 2022+ (.NET Framework 4.8 up to 2024, .NET 8/10 from 2025).
// An MCP client (Claude Code, Claude Desktop, ...) sends C# script code; it runs on Revit's API thread.
// Endpoint: http://localhost:<port>/mcp, port = the first free one of 5248-5257 (one per Revit running the bridge; the first
// Revit opened keeps 5248) or the one forced by the environment variable REVIT_MCP_BRIDGE_PORT. Each bridge lists itself in
// %LOCALAPPDATA%\revit_mcp_bridge\instances\<pid>.json (class Instances), so client\revit_send.ps1 can pick a Revit by model name.
// Script globals: Doc, UIDoc, App (Application), UIApp (UIApplication), Print(object), CancelToken.
// Build + install: Install.ps1 (C# 5 syntax only here: compiled with the .NET Framework csc up to 2024, Roslyn from 2025).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;
using MetadataReaderProvider = System.Reflection.Metadata.MetadataReaderProvider;
using MetadataTokens = System.Reflection.Metadata.Ecma335.MetadataTokens;
using WF = System.Windows.Forms;
using SD = System.Drawing;

namespace RevitMcpBridge
{
    // ---------- globals visible to scripts ----------
    public class ScriptGlobals
    {
        public Document Doc;
        public UIDocument UIDoc;
        public Autodesk.Revit.ApplicationServices.Application App;
        public UIApplication UIApp;
        public CancellationToken CancelToken;
        internal StringBuilder Out = new StringBuilder();
        public void Print(object o) { Out.AppendLine(o == null ? "null" : o.ToString()); }
    }

    // ---------- add-in entry ----------
    public class BridgeApp : IExternalApplication
    {
        internal static string Dir;
        internal static string Year = "2024";   // Revit version running this add-in (set on startup)
        internal static ExternalEvent Event;
        internal static JobHandler Handler;

        // Revit start: rotates the log, hooks the Roslyn resolver, creates the script event, starts the bridge on its port
        // adds the ribbon button, then starts the bridge on its port (Server.StartAuto) with the instance list (each failure is only
        // logged, so Revit always starts).
        // app: Revit's UIControlledApplication. Returns Result.Succeeded always.
        public Result OnStartup(UIControlledApplication app)
        {
            Dir = Path.GetDirectoryName(typeof(BridgeApp).Assembly.Location);
            try { Year = app.ControlledApplication.VersionNumber; } catch (Exception ex) { Log.Write("Revit version: " + ex.Message); }
            Log.Rotate();
            AppDomain.CurrentDomain.AssemblyResolve += OnResolve;
            try
            {
                Handler = new JobHandler();
                Event = ExternalEvent.Create(Handler);
                app.ControlledApplication.DocumentChanged += JobHandler.OnDocChanged;
                try { AddRibbon(app); } catch (Exception ex) { Log.Write("Ribbon: " + ex); }   // first: the window stays reachable if the server fails
                try { Instances.Init(app); } catch (Exception ex) { Log.Write("Instances: " + ex); }
                Server.StartAuto();
            }
            catch (Exception ex)
            {
                Log.Write("STARTUP ERROR: " + ex);
            }
            return Result.Succeeded;
        }

        // Revit closing: stops the server (which deletes this Revit's instance file). app: unused. Returns Result.Succeeded.
        public Result OnShutdown(UIControlledApplication app)
        {
            Server.Stop();
            return Result.Succeeded;
        }

        // Ribbon: tab "Claude" (shared with other add-ins that use it), panel "MCP", one button that opens the Bridge window.
        // app: Revit's UIControlledApplication. Returns nothing; throws if Revit refuses the panel or the button.
        static void AddRibbon(UIControlledApplication app)
        {
            const string tab = "Claude";
            try { app.CreateRibbonTab(tab); }
            catch (Autodesk.Revit.Exceptions.ArgumentException) { }   // the tab already exists (another add-in made it): use it
            RibbonPanel panel = app.CreateRibbonPanel(tab, "MCP");
            var data = new PushButtonData("RevitMcpBridgeWindow", "MCP\nBridge", typeof(BridgeApp).Assembly.Location, typeof(ShowWindowCommand).FullName);
            data.ToolTip = "Revit MCP Bridge: status, port, recent calls, Start / Stop.";
            data.LargeImage = Icon(32);
            data.Image = Icon(16);
            panel.AddItem(data);
        }

        // Ribbon icon: ui\icons\mcp.png next to the add-in, or a drawn "C" circle when the file is missing.
        // size: pixels (16 or 32). Returns the image for the ribbon.
        static System.Windows.Media.ImageSource Icon(int size)
        {
            string file = Path.Combine(Path.Combine(Path.Combine(Dir, "ui"), "icons"), "mcp.png");
            if (File.Exists(file))
            {
                try
                {
                    using (var src = new SD.Bitmap(file))
                    using (var bmp = new SD.Bitmap(src, size, size))
                        return ToImageSource(bmp);
                }
                catch (Exception ex) { Log.Write("Ribbon icon: " + ex.Message); }
            }
            using (var drawn = IconBitmap(size, "C")) return ToImageSource(drawn);
        }

        // Round orange icon with a letter. size: pixels; letter: text in the middle. Returns a new bitmap (caller disposes it).
        internal static SD.Bitmap IconBitmap(int size, string letter)
        {
            var bmp = new SD.Bitmap(size, size);
            using (var g = SD.Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SD.Drawing2D.SmoothingMode.AntiAlias;
                g.TextRenderingHint = SD.Text.TextRenderingHint.AntiAliasGridFit;
                using (var b = new SD.SolidBrush(SD.Color.FromArgb(217, 119, 87)))
                    g.FillEllipse(b, 0, 0, size - 1, size - 1);
                using (var f = new SD.Font("Segoe UI", size * 0.5f, SD.FontStyle.Bold, SD.GraphicsUnit.Pixel))
                using (var sf = new SD.StringFormat { Alignment = SD.StringAlignment.Center, LineAlignment = SD.StringAlignment.Center })
                    g.DrawString(letter, f, SD.Brushes.White, new SD.RectangleF(0, 0, size, size), sf);
            }
            return bmp;
        }

        // WinForms bitmap -> WPF image (the ribbon takes WPF images). bmp: the bitmap (not disposed here). Returns the image.
        static System.Windows.Media.ImageSource ToImageSource(SD.Bitmap bmp)
        {
            IntPtr h = bmp.GetHbitmap();
            try
            {
                return System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(h, IntPtr.Zero, System.Windows.Int32Rect.Empty,
                    System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
            }
            finally { DeleteObject(h); }
        }

        [DllImport("gdi32.dll")]
        static extern bool DeleteObject(IntPtr h);

        // Roslyn and its dependencies live in .\lib (newer versions than the ones Revit ships).
        static Assembly OnResolve(object sender, ResolveEventArgs args)
        {
            try
            {
                var an = new AssemblyName(args.Name);
                string p = Path.Combine(Path.Combine(Dir, "lib"), an.Name + ".dll");
                if (!File.Exists(p)) return null;
                foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (a.IsDynamic) continue;
                    string loc = "";
                    try { loc = a.Location; } catch (NotSupportedException) { }
                    if (string.Equals(loc, p, StringComparison.OrdinalIgnoreCase)) return a;
                }
                var have = AssemblyName.GetAssemblyName(p).Version;
                if (an.Version != null && have < an.Version) return null;
                return Assembly.LoadFrom(p);
            }
            catch (Exception ex) { Log.Write("Resolve " + args.Name + ": " + ex.Message); return null; }
        }
    }

    static class Log
    {
        static readonly object L = new object();
        public static readonly string PathName = Path.Combine(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "revit_mcp_bridge"), "bridge.log");
        public static void Write(string s)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(PathName));
                lock (L) File.AppendAllText(PathName, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + s + "\r\n");
            }
            catch { }
        }

        // the log grew without limit (743 KB on 9 Nov 2026): at Revit start, a log over 2 MB becomes bridge.old.log (the previous old one is replaced).
        // Only here, once per start: the tools write to the same file and never rotate it.
        public const long MaxBytes = 2L * 1024 * 1024;
        public static void Rotate()
        {
            try
            {
                var f = new FileInfo(PathName);
                if (!f.Exists || f.Length <= MaxBytes) return;
                string old = Path.ChangeExtension(PathName, ".old.log");
                lock (L) { if (File.Exists(old)) File.Delete(old); File.Move(PathName, old); }
            }
            catch { }   // another Revit writing at this moment: it rotates at the next start
        }
    }

    // ---------- ribbon button + status window ----------
    [Autodesk.Revit.Attributes.Transaction(Autodesk.Revit.Attributes.TransactionMode.ReadOnly)]
    public class ShowWindowCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            BridgeWindow.ShowIt(data.Application.MainWindowHandle);
            return Result.Succeeded;
        }
    }

    class OwnerHandle : WF.IWin32Window
    {
        readonly IntPtr h;
        public OwnerHandle(IntPtr handle) { h = handle; }
        public IntPtr Handle { get { return h; } }
    }

    class BridgeWindow : WF.Form
    {
        static BridgeWindow inst;
        readonly WF.Label lStatus, lUrl, lJob;
        readonly WF.ListView list;
        readonly WF.Button bToggle, bCancel, bLog, bReclaim;
        readonly WF.ToolTip tips = new WF.ToolTip();
        readonly WF.Timer timer;
        int shown = -1;

        public static void ShowIt(IntPtr owner)
        {
            if (inst == null || inst.IsDisposed)
            {
                inst = new BridgeWindow();
                inst.Show(new OwnerHandle(owner));
            }
            else
            {
                if (inst.WindowState == WF.FormWindowState.Minimized) inst.WindowState = WF.FormWindowState.Normal;
                inst.Activate();
            }
        }

        // Builds the Bridge window: status + URL, current job, recent calls, and the buttons Open log / Cancel script / Re-claim /
        // Start-Stop (Start scans 5248-5257 again through Server.StartAuto). No parameters. Layout in design px (Segoe UI 9 pt =
        // 12 px), like the tools windows: Ui.Apply adds the header and scales it to 14 px
        BridgeWindow()
        {
            Text = "Bridge – Revit " + BridgeApp.Year;     // Ui.Apply: header "Bridge" + "Revit <year>", title bar "Revit MCP · Bridge"
            ClientSize = new SD.Size(544, 352);
            MinimumSize = new SD.Size(460, 300);
            StartPosition = WF.FormStartPosition.CenterParent;
            Font = new SD.Font("Segoe UI", 9f);
            ShowInTaskbar = false;
            var muted = SD.Color.FromArgb(95, 107, 115);         // Ui.Text2

            lStatus = new WF.Label { AutoSize = true, Location = new SD.Point(12, 8), Font = new SD.Font("Segoe UI Semibold", 11f) };
            lUrl = new WF.Label { AutoSize = true, Location = new SD.Point(14, 34), ForeColor = muted };
            lJob = new WF.Label { AutoSize = true, Location = new SD.Point(14, 54) };
            var lRecent = new WF.Label { AutoSize = true, Location = new SD.Point(14, 82), Text = "Recent calls", ForeColor = muted };
            list = new WF.ListView { Location = new SD.Point(12, 102), Size = new SD.Size(520, 198), View = WF.View.Details, HeaderStyle = WF.ColumnHeaderStyle.Nonclickable,
                                     Anchor = WF.AnchorStyles.Top | WF.AnchorStyles.Bottom | WF.AnchorStyles.Left | WF.AnchorStyles.Right };
            list.Columns.Add("Time", 64); list.Columns.Add("Call", 104); list.Columns.Add("Result", 104); list.Columns.Add("Duration", 70); list.Columns.Add("Script", 170);
            // bottom row: secondary buttons on the left, the main one (Start / Stop) on the right
            var bottom = WF.AnchorStyles.Bottom | WF.AnchorStyles.Left;
            bLog = new WF.Button { Text = "Open log", Size = new SD.Size(90, 28), Location = new SD.Point(12, 312), Anchor = bottom };
            bCancel = new WF.Button { Text = "Cancel script", Size = new SD.Size(110, 28), Location = new SD.Point(110, 312), Anchor = bottom };
            bReclaim = new WF.Button { Text = "Re-claim", Size = new SD.Size(100, 28), Location = new SD.Point(228, 312), Anchor = bottom };
            bToggle = new WF.Button { Text = "Stop", Size = new SD.Size(90, 28), Location = new SD.Point(442, 312), Anchor = WF.AnchorStyles.Bottom | WF.AnchorStyles.Right };
            tips.SetToolTip(bReclaim, "Takes the bridge for this Revit: the Revit that has it now lets it go, then it starts here.");
            bToggle.Click += delegate { if (Server.Running) Server.Stop(); else Server.StartAuto(); RefreshUi(); };
            bCancel.Click += delegate { var j = JobHandler.Current; if (j != null) j.Cts.Cancel(); };
            bLog.Click += delegate
            {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Log.PathName) { UseShellExecute = true }); }
                catch (Exception ex) { Log.Write("Open log: " + ex.Message); }
            };
            bReclaim.Click += delegate
            {
                UseWaitCursor = true;
                string msg;
                try { msg = Server.TakeOver(); }
                finally { UseWaitCursor = false; }
                RefreshUi();
                if (msg != null) WF.MessageBox.Show(this, msg, "Revit MCP · Bridge", WF.MessageBoxButtons.OK, WF.MessageBoxIcon.Warning);
            };
            Controls.AddRange(new WF.Control[] { lStatus, lUrl, lJob, lRecent, list, bLog, bCancel, bReclaim, bToggle });
            if (!ApplyDesign()) BasicStyle();

            timer = new WF.Timer { Interval = 1000 };
            timer.Tick += delegate { RefreshUi(); };
            timer.Start();
            FormClosed += delegate { timer.Stop(); timer.Dispose(); tips.Dispose(); };
            RefreshUi();
        }

        // Window design (Ui.cs): header, buttons, table, scaling, + coloured pills in the Result column.
        // No parameters. Returns false when the design could not be applied (the caller then uses BasicStyle).
        bool ApplyDesign()
        {
            try { Ui.Apply(this, bToggle); }
            catch (Exception ex)
            {
                Log.Write("Bridge window design not applied, basic style: " + ex.Message);
                Text = "Revit MCP · Bridge (Revit " + BridgeApp.Year + ")";
                return false;
            }
            // the window is styled already: a failure here only loses the coloured pills (no basic style on top)
            try { Ui.Pills(list, 2); }
            catch (Exception ex) { Log.Write("Bridge window pills: " + ex.Message); }
            return true;
        }

        // Fallback look when Ui.Apply fails: flat buttons, primary colour on Start / Stop. No parameters; returns nothing.
        void BasicStyle()
        {
            BackColor = SD.Color.FromArgb(247, 248, 250); ForeColor = SD.Color.FromArgb(42, 46, 48);
            list.FullRowSelect = true; list.BorderStyle = WF.BorderStyle.FixedSingle;
            foreach (var btn in new[] { bToggle, bCancel, bLog, bReclaim })
            {
                btn.FlatStyle = WF.FlatStyle.Flat; btn.BackColor = SD.Color.White;
                btn.FlatAppearance.BorderColor = SD.Color.FromArgb(221, 226, 230);
            }
            bToggle.BackColor = SD.Color.FromArgb(15, 76, 83); bToggle.ForeColor = SD.Color.White; bToggle.FlatAppearance.BorderColor = bToggle.BackColor;
        }

        void RefreshUi()
        {
            bool on = Server.Running;
            lStatus.Text = on ? "● RUNNING" : "● STOPPED";
            lStatus.ForeColor = on ? SD.Color.FromArgb(46, 125, 50) : SD.Color.FromArgb(179, 38, 30);
            lUrl.Text = on ? "http://localhost:" + Server.Port + "/mcp" : (Server.LastError ?? "Not listening.");
            bToggle.Text = on ? "Stop" : "Start";
            bReclaim.Enabled = !on;                              // this Revit already has the bridge: nothing to re-claim
            var j = JobHandler.Current;
            lJob.Text = j == null ? "Idle" : (j.Started ? "Running " : "Waiting for Revit: ") + j.Tool + (j.Execute ? " (execute)" : "") + "  " + (int)(DateTime.Now - j.T0).TotalSeconds + " s";
            bCancel.Enabled = j != null;
            if (Server.RecentVersion != shown)
            {
                shown = Server.RecentVersion;
                list.BeginUpdate();
                list.Items.Clear();
                foreach (var r in Server.RecentCalls().Reverse()) list.Items.Add(new WF.ListViewItem(r));
                list.EndUpdate();
            }
        }
    }

    // ---------- one request = one job, run on Revit's thread ----------
    class Job
    {
        public string Tool;            // revit_read | revit_write | revit_write_unsafe | revit_status
        public bool Execute;
        public Func<object[], Task<object>> Runner;
        public byte[] Pdb;
        public string FirstLine = "";
        public CancellationTokenSource Cts = new CancellationTokenSource();
        public ManualResetEvent Done = new ManualResetEvent(false);
        public volatile bool Started;
        public volatile bool Abandoned;
        public DateTime T0 = DateTime.Now;
        public string Result = "";
        public bool IsError;
        public List<string> Warnings = new List<string>();
        public int Added, Modified, Deleted;
    }

    class FailureCollector : IFailuresPreprocessor
    {
        readonly Job job;
        public FailureCollector(Job j) { job = j; }
        public FailureProcessingResult PreprocessFailures(FailuresAccessor fa)
        {
            bool err = false;
            foreach (var m in fa.GetFailureMessages())
            {
                string ids = string.Join(",", m.GetFailingElementIds().Select(x => x.ToString()).Take(10).ToArray());
                if (m.GetSeverity() == FailureSeverity.Warning)
                {
                    job.Warnings.Add("warning: " + m.GetDescriptionText() + (ids == "" ? "" : " [" + ids + "]"));
                    fa.DeleteWarning(m);
                }
                else
                {
                    job.Warnings.Add("ERROR: " + m.GetDescriptionText() + (ids == "" ? "" : " [" + ids + "]"));
                    err = true;
                }
            }
            return err ? FailureProcessingResult.ProceedWithRollBack : FailureProcessingResult.Continue;
        }
    }

    class JobHandler : IExternalEventHandler
    {
        internal static volatile Job Current;
        static Job collecting;

        public string GetName() { return "Claude Revit Bridge"; }

        internal static void OnDocChanged(object s, DocumentChangedEventArgs e)
        {
            var j = collecting;
            if (j == null) return;
            j.Added += e.GetAddedElementIds().Count;
            j.Modified += e.GetModifiedElementIds().Count;
            j.Deleted += e.GetDeletedElementIds().Count;
        }

        public void Execute(UIApplication uiapp)
        {
            var j = Current;
            if (j == null || j.Abandoned || j.Started) return;
            j.Started = true;
            ScriptGlobals g = new ScriptGlobals();
            try
            {
                Run(uiapp, j, g);
            }
            catch (Exception ex)
            {
                j.IsError = true;
                j.Result = g.Out.ToString() + "\n--- " + FormatEx(ex, j) + "\n--- nothing changed" + (j.Tool == "revit_write_unsafe" ? " by the host (script's own committed transactions stay)" : "");
                if (j.Warnings.Count > 0) j.Result += "\n" + string.Join("\n", j.Warnings.Take(30).ToArray());
            }
            finally
            {
                collecting = null;
                j.Done.Set();
            }
        }

        static void Run(UIApplication uiapp, Job j, ScriptGlobals g)
        {
            var uidoc = uiapp.ActiveUIDocument;
            if (j.Tool == "revit_status")
            {
                var a = uiapp.Application;
                g.Print("Revit: " + a.VersionName + " (" + a.VersionBuild + ")");
                g.Print("Active document: " + (uidoc == null ? "(none)" : uidoc.Document.Title + " | " + uidoc.Document.PathName));
                if (uidoc != null)
                {
                    g.Print("Active view: " + uidoc.ActiveView.Name + " (" + uidoc.ActiveView.ViewType + ")");
                    g.Print("Selected elements: " + uidoc.Selection.GetElementIds().Count);
                }
                foreach (Document d in a.Documents) g.Print("Open: " + d.Title + (d.IsLinked ? " (link)" : "") + (d.IsFamilyDocument ? " (family)" : ""));
                j.Result = g.Out.ToString();
                return;
            }
            if (uidoc == null) throw new InvalidOperationException("No active document in Revit.");
            var doc = uidoc.Document;
            g.Doc = doc; g.UIDoc = uidoc; g.App = uiapp.Application; g.UIApp = uiapp; g.CancelToken = j.Cts.Token;

            if (j.Tool == "revit_write_unsafe")
            {
                object r = Invoke(j, g);
                j.Result = Output(g, r) + "\n--- UNSAFE: no host transaction; whatever the script committed is in the model.";
                return;
            }

            bool write = j.Tool == "revit_write";
            string footer;
            using (var tg = new TransactionGroup(doc, "Claude: " + (write ? "write" : "read")))
            {
                tg.Start();
                object r;
                using (var t = new Transaction(doc, "Claude script"))
                {
                    t.Start();
                    var fho = t.GetFailureHandlingOptions();
                    fho.SetFailuresPreprocessor(new FailureCollector(j));
                    fho.SetClearAfterRollback(true);
                    t.SetFailureHandlingOptions(fho);
                    try
                    {
                        r = Invoke(j, g);
                    }
                    catch
                    {
                        if (t.GetStatus() == TransactionStatus.Started) t.RollBack();
                        if (tg.GetStatus() == TransactionStatus.Started) tg.RollBack();
                        throw;
                    }
                    if (!write)
                    {
                        t.RollBack();
                    }
                    else
                    {
                        collecting = j;
                        var st = t.Commit();
                        collecting = null;
                        if (st != TransactionStatus.Committed)
                        {
                            if (tg.GetStatus() == TransactionStatus.Started) tg.RollBack();
                            throw new InvalidOperationException("Commit failed (" + st + "). " + string.Join(" | ", j.Warnings.ToArray()));
                        }
                    }
                }
                string counts = "added " + j.Added + ", modified " + j.Modified + ", deleted " + j.Deleted + " element(s)";
                if (!write) { tg.RollBack(); footer = "--- read: rolled back"; }
                else if (j.Execute) { tg.Assimilate(); footer = "--- EXECUTED (one undo step 'Claude: write'): " + counts; }
                else { tg.RollBack(); footer = "--- DRY RUN, rolled back: would have " + counts + ". Re-run with execute=true to apply."; }
                j.Result = Output(g, r) + "\n" + footer;
            }
            if (j.Warnings.Count > 0)
                j.Result += "\n--- " + j.Warnings.Count + " failure message(s):\n" + string.Join("\n", j.Warnings.Take(30).ToArray());
        }

        static object Invoke(Job j, ScriptGlobals g)
        {
            var task = j.Runner(new object[] { g, null });
            return task.GetAwaiter().GetResult();
        }

        static string Output(ScriptGlobals g, object r)
        {
            string s = g.Out.ToString();
            if (r != null) s += "=> " + r;
            return s.TrimEnd();
        }

        internal static string FormatEx(Exception ex, Job j)
        {
            while ((ex is AggregateException || ex is TargetInvocationException) && ex.InnerException != null) ex = ex.InnerException;
            if (ex is OperationCanceledException) return "CANCELLED";
            string s = "ERROR " + ex.GetType().Name + ": " + ex.Message;
            int line = j == null || j.Runner == null ? -1 : ScriptLine(ex, j.Pdb, j.Runner.Method.Module.Assembly);
            if (line > 0) s += "\n    at script line " + line;
            return s;
        }

        // Maps the innermost script stack frame (IL offset) to a source line using the portable PDB.
        static int ScriptLine(Exception ex, byte[] pdb, Assembly asm)
        {
            if (pdb == null) return -1;
            try
            {
                var frames = new System.Diagnostics.StackTrace(ex, false).GetFrames();
                if (frames == null) return -1;
                using (var prov = MetadataReaderProvider.FromPortablePdbStream(new MemoryStream(pdb)))
                {
                    var rd = prov.GetMetadataReader();
                    foreach (var f in frames)
                    {
                        var m = f.GetMethod();
                        if (m == null || m.Module.Assembly != asm) continue;
                        int il = f.GetILOffset();
                        if (il < 0) continue;
                        int line = -1;
                        foreach (var sp in rd.GetMethodDebugInformation(MetadataTokens.MethodDefinitionHandle(m.MetadataToken)).GetSequencePoints())
                        {
                            if (sp.IsHidden) continue;
                            if (sp.Offset <= il) line = sp.StartLine; else break;
                        }
                        if (line > 0) return line;
                    }
                }
            }
            catch { }
            return -1;
        }
    }

    // ---------- C# script compilation (Roslyn from .\lib) ----------
    static class Compiler
    {
        static List<MetadataReference> refs;
        static int n;
        static readonly string[] Usings = {
            "System", "System.Collections.Generic", "System.Linq", "System.Text", "System.IO",
            "Autodesk.Revit.DB", "Autodesk.Revit.DB.Structure", "Autodesk.Revit.DB.Architecture",
            "Autodesk.Revit.UI", "Autodesk.Revit.UI.Selection" };

        static List<MetadataReference> Refs()
        {
            if (refs != null) return refs;
            var paths = new List<string>();
            // .NET 8/10 (Revit 2025+): the framework is the list of trusted platform assemblies; take the ones of the
            // runtime (System.*) and of Windows Desktop (WinForms/WPF), not Revit's own dlls
            string tpa = AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string;
            if (!string.IsNullOrEmpty(tpa))
            {
                var dirs = new[] { Path.GetDirectoryName(typeof(object).Assembly.Location), Path.GetDirectoryName(typeof(WF.Form).Assembly.Location) };
                foreach (var p in tpa.Split(Path.PathSeparator))
                    if (dirs.Any(d => string.Equals(Path.GetDirectoryName(p), d, StringComparison.OrdinalIgnoreCase))) paths.Add(p);
            }
            else
            {
                string fw = RuntimeEnvironment.GetRuntimeDirectory();
                foreach (var f in new[] { "mscorlib", "System", "System.Core", "System.Xml", "System.Xml.Linq", "System.Data",
                                          "System.Drawing", "System.Numerics", "Microsoft.CSharp", "System.Runtime", "netstandard" })
                {
                    string p = Path.Combine(fw, f + ".dll");
                    if (File.Exists(p)) paths.Add(p);
                }
            }
            string revitApi = typeof(Document).Assembly.Location;
            paths.Add(revitApi);
            paths.Add(Path.Combine(Path.GetDirectoryName(revitApi), "RevitAPIUI.dll"));
            paths.Add(typeof(ScriptGlobals).Assembly.Location);
            refs = paths.Select(p => (MetadataReference)MetadataReference.CreateFromFile(p)).ToList();
            return refs;
        }

        // Compile cache (9 Nov 2026): dry run -> execute sends the same code twice; the second call reuses the loaded assembly's delegate
        // (static entry point, a fresh script instance per call = no state kept) and its pdb. Only successful builds are cached; 20 entries, oldest dropped.
        static readonly object cacheLock = new object();
        static readonly Dictionary<string, KeyValuePair<Func<object[], Task<object>>, byte[]>> cache = new Dictionary<string, KeyValuePair<Func<object[], Task<object>>, byte[]>>();
        static readonly Queue<string> cacheOrder = new Queue<string>();

        // Returns null + errors on failure.
        public static Func<object[], Task<object>> Compile(string code, out string errors, out byte[] pdbBytes)
        {
            string key;
            using (var sha = System.Security.Cryptography.SHA256.Create()) key = Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(code)));
            lock (cacheLock)
            {
                KeyValuePair<Func<object[], Task<object>>, byte[]> hit;
                if (cache.TryGetValue(key, out hit)) { errors = null; pdbBytes = hit.Value; return hit.Key; }
            }
            var runner = CompileUncached(code, out errors, out pdbBytes);
            // a script with "static" members would carry their values from the dry run into the execute run: never reused
            if (runner != null && !System.Text.RegularExpressions.Regex.IsMatch(code, @"\bstatic\b"))
                lock (cacheLock)
                {
                    if (!cache.ContainsKey(key))
                    {
                        if (cache.Count >= 20) cache.Remove(cacheOrder.Dequeue());
                        cacheOrder.Enqueue(key);
                    }
                    cache[key] = new KeyValuePair<Func<object[], Task<object>>, byte[]>(runner, pdbBytes);
                }
            return runner;
        }

        static Func<object[], Task<object>> CompileUncached(string code, out string errors, out byte[] pdbBytes)
        {
            errors = null;
            pdbBytes = null;
            var po = new CSharpParseOptions(LanguageVersion.Latest, DocumentationMode.None, SourceCodeKind.Script);
            var tree = CSharpSyntaxTree.ParseText(SourceText.From(code, Encoding.UTF8), po, "script.csx");
            var co = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, usings: Usings,
                                                  optimizationLevel: OptimizationLevel.Debug, allowUnsafe: true);
            var comp = CSharpCompilation.CreateScriptCompilation("ClaudeScript" + Interlocked.Increment(ref n), tree, Refs(), co,
                                                                 null, typeof(object), typeof(ScriptGlobals));
            using (var pe = new MemoryStream())
            using (var pdb = new MemoryStream())
            {
                var r = comp.Emit(pe, pdb, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb));
                if (!r.Success)
                {
                    errors = "COMPILE ERRORS:\n" + string.Join("\n", r.Diagnostics
                        .Where(d => d.Severity == DiagnosticSeverity.Error).Take(20)
                        .Select(d => "  line " + (d.Location.GetLineSpan().StartLinePosition.Line + 1) + ": " + d.Id + " " + d.GetMessage()).ToArray());
                    return null;
                }
                pdbBytes = pdb.ToArray();
                var asm = Assembly.Load(pe.ToArray(), pdbBytes);
                var ep = comp.GetEntryPoint(CancellationToken.None);
                var type = asm.GetType(ep.ContainingType.MetadataName, true);
                var mi = type.GetMethod(ep.MetadataName, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                return (Func<object[], Task<object>>)Delegate.CreateDelegate(typeof(Func<object[], Task<object>>), mi);
            }
        }
    }

    // ---------- instance list: %LOCALAPPDATA%\revit_mcp_bridge\instances\<pid>.json ----------
    // One file per listening bridge = { port, pid, revit (version), docs (titles of the open, non-linked models) },
    // so revit_send.ps1 can pick a Revit by model name. Written when the bridge starts and when a model opens / is
    // created / is saved as / closes; deleted when the bridge stops. A file left by a crashed Revit is skipped by revit_send.ps1.
    static class Instances
    {
        // guards openModelTitles and the file itself (Write / Delete run on the Revit thread and on the server's threads)
        static readonly object FileLock = new object();
        // titles of the open, non-linked models of this Revit (refreshed by the document events)
        static string[] openModelTitles = new string[0];
        static readonly int ProcessId = System.Diagnostics.Process.GetCurrentProcess().Id;
        // Revit version written in the file; copied from BridgeApp.Year by Init, so Write never touches BridgeApp
        // (RevitAPIUI does not load outside Revit: tests\host runs Write without it)
        internal static string RevitVersion = "2024";
        // %LOCALAPPDATA%\revit_mcp_bridge\instances\<pid>.json (next to bridge.log)
        static readonly string FilePath = Path.Combine(Path.Combine(Path.GetDirectoryName(Log.PathName), "instances"), ProcessId + ".json");

        // Keeps the Revit version and subscribes to the document events that change the list of open models.
        // app: the add-in's UIControlledApplication (OnStartup, after BridgeApp.Year is set). Returns nothing.
        public static void Init(UIControlledApplication app)
        {
            RevitVersion = BridgeApp.Year;
            var revitEvents = app.ControlledApplication;
            revitEvents.DocumentOpened += (sender, args) => RefreshModels(sender);
            revitEvents.DocumentCreated += (sender, args) => RefreshModels(sender);
            revitEvents.DocumentSavedAs += (sender, args) => RefreshModels(sender);
            revitEvents.DocumentClosed += (sender, args) => RefreshModels(sender);   // after the close: the closed model is no longer in Documents
        }

        // Re-reads the open, non-linked models and rewrites the file.
        // sender: the event's sender (the Revit Application); anything else is ignored. Returns nothing; errors only go to bridge.log.
        static void RefreshModels(object sender)
        {
            try
            {
                var revitApp = sender as Autodesk.Revit.ApplicationServices.Application;
                if (revitApp == null) return;
                var titles = new List<string>();
                foreach (Document doc in revitApp.Documents) if (!doc.IsLinked) titles.Add(doc.Title);
                lock (FileLock) openModelTitles = titles.ToArray();
                Write();
            }
            catch (Exception ex) { Log.Write("Instances: " + ex.Message); }
        }

        // Writes { port, pid, revit, docs } for this Revit, only while its bridge is listening. No parameters; returns nothing
        // (errors only go to bridge.log). Running is checked inside the lock Delete also takes, so a Stop on another thread
        // can never leave a file behind.
        public static void Write()
        {
            try
            {
                lock (FileLock)
                {
                    if (!Server.Running) return;
                    var entry = new Dictionary<string, object>();
                    entry["port"] = Server.Port;
                    entry["pid"] = ProcessId;
                    entry["revit"] = RevitVersion;
                    entry["docs"] = openModelTitles;
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                    string tempPath = FilePath + ".tmp";   // write then swap: revit_send.ps1 never reads a half-written file
                    File.WriteAllText(tempPath, Json.Write(entry), new UTF8Encoding(false));
                    Retry(delegate { if (File.Exists(FilePath)) File.Replace(tempPath, FilePath, null); else File.Move(tempPath, FilePath); });
                }
            }
            catch (Exception ex) { Log.Write("Instances: " + ex.Message); }
        }

        // Deletes this Revit's file (its bridge stopped or Revit is closing). No parameters; returns nothing (errors only go to bridge.log).
        public static void Delete()
        {
            try { lock (FileLock) Retry(delegate { if (File.Exists(FilePath)) File.Delete(FilePath); }); }
            catch (Exception ex) { Log.Write("Instances: " + ex.Message); }
        }

        // Runs fileAction up to 3 times, 50 ms apart, when the file is busy (revit_send.ps1 reading it blocks a swap / delete
        // for a few ms). fileAction: the file operation. Returns nothing; rethrows the last error after the third attempt.
        static void Retry(Action fileAction)
        {
            for (int attempt = 1; ; attempt++)
            {
                try { fileAction(); return; }
                catch (IOException) { if (attempt >= 3) throw; Thread.Sleep(50); }
                catch (UnauthorizedAccessException) { if (attempt >= 3) throw; Thread.Sleep(50); }
            }
        }
    }

    // ---------- minimal HTTP server + MCP (JSON-RPC) ----------
    static class Server
    {
        static TcpListener listener;
        static volatile bool running;
        static int port = 5248;
        static readonly object busyLock = new object();
        static readonly List<string[]> recent = new List<string[]>();
        static int recentVersion;

        public static bool Running { get { return running; } }
        public static int Port { get { return port; } }
        public static string LastError;
        public static int RecentVersion { get { return recentVersion; } }

        // one call = { time, tool, result, duration, first line of the script } (columns of the Bridge window)
        public static string[][] RecentCalls()
        {
            lock (recent) return recent.ToArray();
        }

        static void AddRecent(Job j, string outcome)
        {
            // result as a pill of the design system: OK green, FAILED red
            string res = outcome == "ok" ? "OK" : outcome == "COMPILE ERROR" ? "FAILED (compile)" : "FAILED";
            var s = new[] { DateTime.Now.ToString("HH:mm:ss"), j.Tool.Replace("revit_", "") + (j.Execute ? " (execute)" : ""), res,
                            ((int)(DateTime.Now - j.T0).TotalMilliseconds) + " ms", j.FirstLine };
            lock (recent)
            {
                recent.Add(s);
                if (recent.Count > 100) recent.RemoveAt(0);
                recentVersion++;
            }
        }

        // Several Revit at once (18 Nov 2026): each takes the first free port of 5248-5257, so the first Revit opened keeps 5248.
        // REVIT_MCP_BRIDGE_PORT forces one port (no scan). revit_send.ps1 finds the port in Instances' file.
        public const int FirstPort = 5248, LastPort = 5257;

        // Port forced by the environment variable REVIT_MCP_BRIDGE_PORT. No parameters.
        // Returns ParsePort of its value: the port, or 0 (= no forced port: scan 5248-5257).
        internal static int EnvPort()
        {
            return ParsePort(Environment.GetEnvironmentVariable("REVIT_MCP_BRIDGE_PORT"));
        }

        // Pure rule for a forced port (no environment access, tested in tests\host). portText: the variable's value (null = unset).
        // Returns the port when the text is a whole number from 1 to 65535, otherwise 0.
        internal static int ParsePort(string portText)
        {
            int parsedPort;
            return !string.IsNullOrEmpty(portText) && int.TryParse(portText, out parsedPort) && parsedPort > 0 && parsedPort <= 65535 ? parsedPort : 0;
        }

        // Starts listening: on the forced port if REVIT_MCP_BRIDGE_PORT is set, else on the first free port of 5248-5257.
        // No parameters; returns nothing. If every port is busy, LastError says so and Port is left at 5248 for Re-claim.
        public static void StartAuto()
        {
            if (running) return;
            int forcedPort = EnvPort();
            if (forcedPort > 0) { Start(forcedPort); return; }
            for (int candidatePort = FirstPort; candidatePort <= LastPort && !running; candidatePort++) Start(candidatePort, true);
            if (running) return;
            port = FirstPort;   // Re-claim then asks the first Revit for 5248
            LastError = "Ports " + FirstPort + "-" + LastPort + " all busy or not usable (see bridge.log). Press Re-claim to take " + FirstPort + ".";
            Log.Write("Could not listen: ports " + FirstPort + "-" + LastPort + " all busy or not usable");
        }

        // Listens on one port and, on success, writes this Revit's instance file.
        // listenPort: the port to try. scanning: true while StartAuto tries 5248-5257 (a busy port is normal there, so no
        // log line / LastError; StartAuto reports if all are busy). Returns nothing; Running says whether it worked.
        public static void Start(int listenPort, bool scanning = false)
        {
            if (running) return;
            port = listenPort;
            try
            {
                listener = new TcpListener(IPAddress.Loopback, port);
                listener.Start();
            }
            catch (Exception ex)
            {
                if (scanning)
                {
                    // busy = another Revit has it (normal, silent); any other cause (reserved range, permissions) is logged
                    var socketError = ex as SocketException;
                    if (socketError == null || socketError.SocketErrorCode != SocketError.AddressAlreadyInUse)
                        Log.Write("Port " + port + " not usable, trying the next one: " + ex.Message);
                    return;
                }
                LastError = "Port " + port + " busy (another Revit running the bridge?). Press Re-claim to take it.";
                Log.Write("Could not listen on port " + port + " (another Revit already running the bridge?): " + ex.Message);
                return;
            }
            LastError = null;
            running = true;
            var t = new Thread(Loop);
            t.IsBackground = true;
            t.Name = "RevitMcpBridge";
            t.Start();
            Log.Write("Listening on http://localhost:" + port + "/mcp (pid " + System.Diagnostics.Process.GetCurrentProcess().Id + ")");
            Instances.Write();
        }

        // Port held by another Revit: ask it to let go (POST /release), then listen here.
        // Returns null on success, otherwise the reason to show.
        public static string TakeOver()
        {
            if (running) return null;
            // Re-claim always asks for the first port (5248, the default bridge), not the port this Revit scanned to last:
            // that one may belong to another Revit by now (18 Nov 2026)
            int forcedPort = EnvPort();
            port = forcedPort > 0 ? forcedPort : FirstPort;
            int pid = System.Diagnostics.Process.GetCurrentProcess().Id;
            try
            {
                var rq = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + port + "/release");
                rq.Method = "POST";
                rq.Timeout = 3000;
                rq.Proxy = null;
                rq.Headers["X-Pid"] = pid.ToString();
                rq.ContentLength = 0;
                using (rq.GetResponse()) { }
            }
            catch (WebException ex)
            {
                var r = ex.Response as HttpWebResponse;
                if (r != null && r.StatusCode == HttpStatusCode.Conflict)
                    return "The other Revit is running a script right now. Wait for it to finish (or cancel it there) and try again.";
                if (r != null && r.StatusCode == HttpStatusCode.MethodNotAllowed)
                    return "The other Revit has an older bridge that cannot be disconnected from here.\n\nPress Stop in its Bridge window, or close that Revit, then press Start here.";
                // nobody answered: the port may have been freed meanwhile, just try to start
            }
            for (int i = 0; i < 20 && !running; i++)
            {
                Start(port);
                if (!running) Thread.Sleep(150);
            }
            if (running) { Log.Write("Took over port " + port + " from another Revit"); return null; }
            return "Port " + port + " is still busy. Press Stop in the other Revit's Bridge window, or close it.";
        }

        // Stops listening and deletes this Revit's instance file (Stop button, /release from another Revit, Revit closing).
        // No parameters; returns nothing (a listener that fails to close is only logged).
        public static void Stop()
        {
            if (running) Log.Write("Stopped");
            running = false;
            try { if (listener != null) listener.Stop(); } catch (Exception ex) { Log.Write("Stop: listener not closed: " + ex.Message); }
            Instances.Delete();
        }

        static void Loop()
        {
            while (running)
            {
                try
                {
                    var c = listener.AcceptTcpClient();
                    ThreadPool.QueueUserWorkItem(Serve, c);
                }
                catch (Exception ex)
                {
                    if (running) Log.Write("accept: " + ex.Message);
                }
            }
        }

        static void Serve(object o)
        {
            var c = (TcpClient)o;
            try
            {
                using (c)
                {
                    var s = c.GetStream();
                    s.ReadTimeout = 30000;
                    string head = ReadHead(s);
                    if (head == null) return;
                    var lines = head.Split(new[] { "\r\n" }, StringSplitOptions.None);
                    var first = lines[0].Split(' ');
                    string method = first[0];
                    string path = first.Length > 1 ? first[1] : "/";
                    int len = 0;
                    string origin = null, host = null, ctype = "";
                    foreach (var l in lines)
                    {
                        if (l.StartsWith("content-length:", StringComparison.OrdinalIgnoreCase)) int.TryParse(l.Substring(15).Trim(), out len);
                        else if (l.StartsWith("origin:", StringComparison.OrdinalIgnoreCase)) origin = l.Substring(7).Trim();
                        else if (l.StartsWith("host:", StringComparison.OrdinalIgnoreCase)) host = l.Substring(5).Trim();
                        else if (l.StartsWith("content-type:", StringComparison.OrdinalIgnoreCase)) ctype = l.Substring(13).Trim();
                    }
                    // Only local tools may talk to the bridge: browsers always send Origin on a cross-site POST (blocks a web page
                    // posting a script), and a Host other than this machine means DNS rebinding. The send scripts send neither.
                    string reject = RejectReason(method, path, origin, host, ctype, len);
                    if (reject != null)
                    {
                        Log.Write("Request refused (" + method + " " + path + ", origin " + (origin ?? "-") + ", host " + (host ?? "-") + "): " + reject);
                        if (len > 0 && len <= MaxBody) ReadExact(s, len);   // read it (never run): closing with unread data resets the connection before the answer arrives
                        Send(s, reject.StartsWith("body") ? 413 : 403, "{\"error\":\"" + reject + "\"}", false);
                        return;
                    }
                    byte[] body = ReadExact(s, len);

                    if (method == "POST" && path.StartsWith("/mcp"))
                    {
                        int code; string resp; bool init;
                        Mcp(Encoding.UTF8.GetString(body), out code, out resp, out init);
                        Send(s, code, resp, init);
                    }
                    else if (method == "POST" && path == "/release")
                    {
                        // another Revit asked for the port (its Re-claim button)
                        if (JobHandler.Current != null) { Send(s, 409, "{\"released\":false,\"reason\":\"script running\"}", false); return; }
                        string who = "";
                        foreach (var l in lines)
                            if (l.StartsWith("x-pid:", StringComparison.OrdinalIgnoreCase)) who = l.Substring(6).Trim();
                        Send(s, 200, "{\"released\":true}", false);
                        Log.Write("Port released to another Revit" + (who != "" ? " (pid " + who + ")" : ""));
                        Stop();
                        LastError = "Disconnected: another Revit" + (who != "" ? " (pid " + who + ")" : "") + " took the bridge. Press Re-claim to take it back.";
                    }
                    else if (method == "GET" && (path == "/" || path == "/status"))
                        Send(s, 200, "{\"server\":\"revit-mcp-bridge\",\"revit\":\"" + BridgeApp.Year + "\",\"busy\":" + (JobHandler.Current != null ? "true" : "false") + "}", false);
                    else
                        Send(s, 405, "", false);
                }
            }
            catch (Exception ex) { Log.Write("serve: " + ex.Message); }
        }

        const int MaxBody = 16 * 1024 * 1024;

        // null = accepted; otherwise the reason (a reason starting with "body" is answered 413, the rest 403)
        static string RejectReason(string method, string path, string origin, string host, string ctype, int len)
        {
            if (origin != null) return "requests from a web page (Origin header) are not accepted";
            if (!LocalHost(host)) return "host is not this machine";
            if (len < 0 || len > MaxBody) return "body too large (" + len + " bytes, max " + MaxBody + ")";
            if (method == "POST" && path.StartsWith("/mcp") && !ctype.StartsWith("application/json", StringComparison.OrdinalIgnoreCase))
                return "content type must be application/json";
            return null;
        }

        static bool LocalHost(string host)
        {
            if (string.IsNullOrEmpty(host)) return false;
            string h = host.ToLowerInvariant(), p = ":" + port;
            if (h.EndsWith(p)) h = h.Substring(0, h.Length - p.Length);
            return h == "localhost" || h == "127.0.0.1" || h == "[::1]";
        }

        static string ReadHead(NetworkStream s)
        {
            var buf = new List<byte>();
            while (buf.Count < 65536)
            {
                int b = s.ReadByte();
                if (b < 0) return null;
                buf.Add((byte)b);
                int k = buf.Count;
                if (k >= 4 && buf[k - 4] == 13 && buf[k - 3] == 10 && buf[k - 2] == 13 && buf[k - 1] == 10)
                    return Encoding.ASCII.GetString(buf.ToArray(), 0, k - 4);
            }
            return null;
        }

        static byte[] ReadExact(NetworkStream s, int len)
        {
            var b = new byte[len];
            int got = 0;
            while (got < len)
            {
                int r = s.Read(b, got, len - got);
                if (r <= 0) break;
                got += r;
            }
            return b;
        }

        static void Send(NetworkStream s, int code, string body, bool sessionHeader)
        {
            var bytes = Encoding.UTF8.GetBytes(body ?? "");
            string reason = code == 200 ? "OK" : code == 202 ? "Accepted" : code == 405 ? "Method Not Allowed" : code == 409 ? "Conflict" : code == 403 ? "Forbidden" : code == 413 ? "Payload Too Large" : "Error";
            var h = new StringBuilder();
            h.Append("HTTP/1.1 " + code + " " + reason + "\r\n");
            h.Append("Content-Type: application/json; charset=utf-8\r\n");
            h.Append("Content-Length: " + bytes.Length + "\r\n");
            if (sessionHeader) h.Append("Mcp-Session-Id: " + Guid.NewGuid().ToString("N") + "\r\n");
            h.Append("Connection: close\r\n\r\n");
            var hb = Encoding.ASCII.GetBytes(h.ToString());
            s.Write(hb, 0, hb.Length);
            s.Write(bytes, 0, bytes.Length);
            s.Flush();
        }

        static void Mcp(string body, out int code, out string resp, out bool init)
        {
            code = 200; init = false;
            Dictionary<string, object> req;
            try { req = (Dictionary<string, object>)Json.Parse(body); }
            catch { resp = Json.Write(Err(null, -32700, "Parse error")); return; }
            object id = req.ContainsKey("id") ? req["id"] : null;
            string m = req.ContainsKey("method") ? req["method"] as string : null;
            var prms = req.ContainsKey("params") ? req["params"] as Dictionary<string, object> : null;
            if (prms == null) prms = new Dictionary<string, object>();

            if (id == null) { code = 202; resp = ""; return; } // notification

            object result;
            if (m == "initialize")
            {
                init = true;
                result = new Dictionary<string, object> {
                    { "protocolVersion", prms.ContainsKey("protocolVersion") ? prms["protocolVersion"] : "2025-03-26" },
                    { "capabilities", new Dictionary<string, object> { { "tools", new Dictionary<string, object>() } } },
                    { "serverInfo", new Dictionary<string, object> { { "name", "revit-mcp-bridge-" + BridgeApp.Year }, { "version", "1.0" } } },
                    { "instructions", "Runs C# script code inside the active Revit " + BridgeApp.Year + " document. Globals: Doc, UIDoc, App, UIApp, Print(object), CancelToken. " +
                                      "revit_read always rolls back. revit_write is a dry run unless execute=true (only after the user approves the dry-run summary)." }
                };
            }
            else if (m == "ping") result = new Dictionary<string, object>();
            else if (m == "tools/list") result = new Dictionary<string, object> { { "tools", Tools() } };
            else if (m == "tools/call")
            {
                string name = prms.ContainsKey("name") ? prms["name"] as string : "";
                var args = prms.ContainsKey("arguments") ? prms["arguments"] as Dictionary<string, object> : null;
                if (args == null) args = new Dictionary<string, object>();
                bool isError;
                string text = Call(name, args, out isError);
                result = new Dictionary<string, object> {
                    { "content", new object[] { new Dictionary<string, object> { { "type", "text" }, { "text", text } } } },
                    { "isError", isError } };
            }
            else { resp = Json.Write(Err(id, -32601, "Method not found: " + m)); return; }

            resp = Json.Write(new Dictionary<string, object> { { "jsonrpc", "2.0" }, { "id", id }, { "result", result } });
        }

        static Dictionary<string, object> Err(object id, int c, string msg)
        {
            return new Dictionary<string, object> { { "jsonrpc", "2.0" }, { "id", id },
                { "error", new Dictionary<string, object> { { "code", c }, { "message", msg } } } };
        }

        static object Tool(string name, string desc, Dictionary<string, object> props, string[] required)
        {
            return new Dictionary<string, object> { { "name", name }, { "description", desc },
                { "inputSchema", new Dictionary<string, object> { { "type", "object" }, { "properties", props }, { "required", required } } } };
        }

        static Dictionary<string, object> P(string type, string desc)
        {
            return new Dictionary<string, object> { { "type", type }, { "description", desc } };
        }

        static object[] Tools()
        {
            const string g = " Globals: Doc, UIDoc, App (Application), UIApp (UIApplication), Print(object), CancelToken (call CancelToken.ThrowIfCancellationRequested() in loops). " +
                             "Default usings: System, System.Linq, System.Collections.Generic, System.Text, System.IO, Autodesk.Revit.DB(.Structure/.Architecture), Autodesk.Revit.UI(.Selection). " +
                             "Statements run top-level (C# script); classes and extra 'using' lines are allowed. Do not start your own Transaction.";
            var code = P("string", "C# script code.");
            var timeout = P("integer", "Seconds to wait for the result (default 590, max 3600).");
            return new object[] {
                Tool("revit_read", "Run C# in the active document inside a transaction that is ALWAYS rolled back." + g,
                     new Dictionary<string, object> { { "code", code }, { "timeout", timeout } }, new[] { "code" }),
                Tool("revit_write", "Run C# that modifies the active document. Dry run by default (rolled back, reports added/modified/deleted counts). " +
                     "execute=true commits as one undo step - only after the user approved the dry run." + g,
                     new Dictionary<string, object> { { "code", code }, { "execute", P("boolean", "Commit the changes (default false).") }, { "timeout", timeout } }, new[] { "code" }),
                Tool("revit_write_unsafe", "Run C# with NO host transaction (script manages its own Transactions, e.g. to save, sync or open views). Changes are real. Only with explicit user approval.",
                     new Dictionary<string, object> { { "code", code }, { "timeout", timeout } }, new[] { "code" }),
                Tool("revit_status", "Revit version, active document/view, open documents, and whether a script is running.",
                     new Dictionary<string, object>(), new string[0]),
                Tool("revit_cancel", "Request cancellation of the running script (works where the script calls CancelToken.ThrowIfCancellationRequested()).",
                     new Dictionary<string, object>(), new string[0])
            };
        }

        static string Call(string name, Dictionary<string, object> args, out bool isError)
        {
            isError = false;
            var cur = JobHandler.Current;
            if (name == "revit_cancel")
            {
                if (cur == null) return "Nothing is running.";
                cur.Cts.Cancel();
                return "Cancellation requested for " + cur.Tool + " (running " + (int)(DateTime.Now - cur.T0).TotalSeconds + " s).";
            }
            if (name != "revit_read" && name != "revit_write" && name != "revit_write_unsafe" && name != "revit_status")
            {
                isError = true;
                return "Unknown tool: " + name;
            }
            if (name == "revit_status" && cur != null)
                return "BUSY: " + cur.Tool + (cur.Started ? " running " : " waiting for Revit ") + (int)(DateTime.Now - cur.T0).TotalSeconds + " s.";

            var j = new Job();
            j.Tool = name;
            j.Execute = args.ContainsKey("execute") && args["execute"] is bool && (bool)args["execute"];
            int timeout = 590;
            if (args.ContainsKey("timeout")) { try { timeout = Math.Max(5, Math.Min(3600, Convert.ToInt32(args["timeout"]))); } catch { } }

            if (name != "revit_status")
            {
                string code = args.ContainsKey("code") ? args["code"] as string : null;
                if (string.IsNullOrWhiteSpace(code)) { isError = true; return "Missing 'code'."; }
                string errors;
                j.FirstLine = code.Split('\n').Select(x => x.Trim()).FirstOrDefault(x => x != "" && !x.StartsWith("//") && !x.StartsWith("CancelToken")) ?? "";
                if (j.FirstLine.Length > 60) j.FirstLine = j.FirstLine.Substring(0, 60) + "…";
                try { j.Runner = Compiler.Compile(code, out errors, out j.Pdb); }
                catch (Exception ex) { isError = true; Log.Write("compile crash: " + ex); return "Compiler crashed: " + ex.Message; }
                if (j.Runner == null) { isError = true; AddRecent(j, "COMPILE ERROR"); return errors; }
            }

            lock (busyLock)
            {
                if (JobHandler.Current != null) { isError = true; return "BUSY: another script is running (" + JobHandler.Current.Tool + "). Use revit_status / revit_cancel."; }
                JobHandler.Current = j;
            }
            try
            {
                var raise = BridgeApp.Event.Raise();
                if (raise != ExternalEventRequest.Accepted && raise != ExternalEventRequest.Pending)
                {
                    isError = true;
                    return "Revit refused the request (" + raise + ").";
                }
                if (!j.Done.WaitOne(TimeSpan.FromSeconds(timeout)))
                {
                    if (!j.Started)
                    {
                        j.Abandoned = true;
                        isError = true;
                        return "Revit did not pick up the request in " + timeout + " s (a dialog open, an edit mode active, or Revit busy?). Nothing ran.";
                    }
                    j.Cts.Cancel();
                    if (!j.Done.WaitOne(TimeSpan.FromSeconds(30)))
                    {
                        isError = true;
                        return "TIMEOUT after " + timeout + " s; cancellation requested but the script is still running. Check revit_status.";
                    }
                }
                isError = j.IsError;
                AddRecent(j, j.IsError ? "ERROR" : "ok");
                Log.Write(name + (j.Execute ? " (execute)" : "") + " " + (int)(DateTime.Now - j.T0).TotalMilliseconds + " ms" + (j.IsError ? " ERROR" : ""));
                return j.Result;
            }
            finally
            {
                lock (busyLock)
                {
                    // keep the job "current" while it is still running on Revit's thread
                    if (j.Done.WaitOne(0) || j.Abandoned) { if (JobHandler.Current == j) JobHandler.Current = null; }
                    else ThreadPool.QueueUserWorkItem(_ => { j.Done.WaitOne(); lock (busyLock) { if (JobHandler.Current == j) JobHandler.Current = null; } });
                }
            }
        }
    }

    // ---------- compatibility (9 Nov 2026): the same source builds for Revit 2023 to 2026+ ----------
    // ElementId as int: IntegerValue up to Revit 2025 (same as before); Revit 2026 removed it (/define:REVIT2026_OR_GREATER).
    static class RevitIds
    {
        public static int IntId(this ElementId id)
        {
#if REVIT2026_OR_GREATER
            return checked((int)id.Value);
#else
            return id.IntegerValue;
#endif
        }
    }

    // Minimal JSON in place of JavaScriptSerializer (System.Web.Extensions does not exist on .NET 8/10).
    // Parse: object -> Dictionary<string, object>, array -> object[], string, bool, null, number -> int, long or double.
    // Like JavaScriptSerializer it also takes 'single-quoted' strings and unquoted keys (ribbon.json is edited by hand).
    // Write: null, string, bool, numbers, IDictionary<string, object>, any other IEnumerable as an array, anything else as its text.
    static class Json
    {
        public static object Parse(string s)
        {
            if (s == null) throw new FormatException("JSON: no text");
            int i = 0;
            object v = Value(s, ref i, 0);
            Ws(s, ref i);
            if (i != s.Length) throw new FormatException("JSON: extra text at " + i);
            return v;
        }

        static void Ws(string s, ref int i) { while (i < s.Length && (s[i] == ' ' || s[i] == '\t' || s[i] == '\n' || s[i] == '\r')) i++; }

        static void Expect(string s, ref int i, char c)
        {
            Ws(s, ref i);
            if (i >= s.Length || s[i] != c) throw new FormatException("JSON: '" + c + "' expected at " + i);
            i++;
        }

        // depth limit like JavaScriptSerializer (RecursionLimit 100): a deeply nested body must not overflow the stack and close Revit
        static object Value(string s, ref int i, int depth)
        {
            if (depth > 100) throw new FormatException("JSON: nested deeper than 100");
            Ws(s, ref i);
            if (i >= s.Length) throw new FormatException("JSON: unexpected end");
            char c = s[i];
            if (c == '{')
            {
                i++;
                var d = new Dictionary<string, object>();
                Ws(s, ref i);
                if (i < s.Length && s[i] == '}') { i++; return d; }
                while (true)
                {
                    Ws(s, ref i);
                    if (i >= s.Length) throw new FormatException("JSON: key expected at " + i);
                    string k = s[i] == '"' || s[i] == '\'' ? Str(s, ref i) : Key(s, ref i);
                    Expect(s, ref i, ':');
                    d[k] = Value(s, ref i, depth + 1);
                    Ws(s, ref i);
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    Expect(s, ref i, '}');
                    return d;
                }
            }
            if (c == '[')
            {
                i++;
                var l = new List<object>();
                Ws(s, ref i);
                if (i < s.Length && s[i] == ']') { i++; return l.ToArray(); }
                while (true)
                {
                    l.Add(Value(s, ref i, depth + 1));
                    Ws(s, ref i);
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    Expect(s, ref i, ']');
                    return l.ToArray();
                }
            }
            if (c == '"' || c == '\'') return Str(s, ref i);
            if (Word(s, ref i, "true")) return true;
            if (Word(s, ref i, "false")) return false;
            if (Word(s, ref i, "null")) return null;
            return Num(s, ref i);
        }

        static bool Word(string s, ref int i, string w)
        {
            if (i + w.Length > s.Length || string.CompareOrdinal(s, i, w, 0, w.Length) != 0) return false;
            i += w.Length;
            return true;
        }

        static object Num(string s, ref int i)
        {
            int a = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
            string n = s.Substring(a, i - a);
            if (n.Length == 0) throw new FormatException("JSON: unexpected '" + s[a] + "' at " + a);
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            if (n.IndexOfAny(new[] { '.', 'e', 'E' }) < 0)
            {
                int iv; long lv;
                if (int.TryParse(n, System.Globalization.NumberStyles.AllowLeadingSign, inv, out iv)) return iv;
                if (long.TryParse(n, System.Globalization.NumberStyles.AllowLeadingSign, inv, out lv)) return lv;
            }
            double dv;
            if (double.TryParse(n, System.Globalization.NumberStyles.Float, inv, out dv)) return dv;
            throw new FormatException("JSON: bad number '" + n + "' at " + a);
        }

        // unquoted key, as JavaScriptSerializer took it ({tab: "Claude"})
        static string Key(string s, ref int i)
        {
            int a = i;
            while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '_' || s[i] == '$')) i++;
            if (i == a) throw new FormatException("JSON: key expected at " + a);
            return s.Substring(a, i - a);
        }

        static string Str(string s, ref int i)
        {
            char q = s[i++];   // opening quote: " or ' (JavaScriptSerializer took both)
            var sb = new StringBuilder();
            while (true)
            {
                if (i >= s.Length) throw new FormatException("JSON: unterminated string");
                char c = s[i++];
                if (c == q) return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                if (i >= s.Length) throw new FormatException("JSON: unterminated string");
                char e = s[i++];
                switch (e)
                {
                    case '"': sb.Append('"'); break;
                    case '\'': sb.Append('\''); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        if (i + 4 > s.Length) throw new FormatException("JSON: bad \\u escape at " + i);
                        sb.Append((char)Convert.ToInt32(s.Substring(i, 4), 16));
                        i += 4;
                        break;
                    default: throw new FormatException("JSON: bad escape at " + (i - 1));
                }
            }
        }

        public static string Write(object v)
        {
            var sb = new StringBuilder();
            W(sb, v);
            return sb.ToString();
        }

        static void W(StringBuilder sb, object v)
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            if (v == null) { sb.Append("null"); return; }
            if (v is string || v is char) { Q(sb, v.ToString()); return; }
            if (v is bool) { sb.Append((bool)v ? "true" : "false"); return; }
            if (v is double || v is float)
            {
                double d = Convert.ToDouble(v, inv);
                if (double.IsNaN(d) || double.IsInfinity(d)) sb.Append("null"); else sb.Append(d.ToString("R", inv));
                return;
            }
            if (v is int || v is long || v is short || v is byte || v is uint || v is ulong || v is ushort || v is sbyte || v is decimal)
            { sb.Append(Convert.ToString(v, inv)); return; }
            var dict = v as IDictionary<string, object>;
            if (dict != null)
            {
                sb.Append('{');
                bool first = true;
                foreach (var kv in dict)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    Q(sb, kv.Key); sb.Append(':'); W(sb, kv.Value);
                }
                sb.Append('}');
                return;
            }
            var list = v as System.Collections.IEnumerable;
            if (list != null)
            {
                sb.Append('[');
                bool first = true;
                foreach (var o in list) { if (!first) sb.Append(','); first = false; W(sb, o); }
                sb.Append(']');
                return;
            }
            Q(sb, v.ToString());
        }

        static void Q(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < ' ' || c == '\u2028' || c == '\u2029') sb.Append("\\u").Append(((int)c).ToString("x4")); else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
    }
}
