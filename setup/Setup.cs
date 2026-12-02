// Revit MCP Bridge Setup: one .exe that carries the package (embedded resource "payload.zip" = the release zip) and runs its
// Install.ps1 in a small window. Built by setup.ps1 with the .NET Framework csc (C# 5), runs on any Windows with .NET Framework 4.8.
// The add-in is still compiled on the target PC by Install.ps1, so every Revit 2022+ installed there is covered (2027 included).
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using WF = System.Windows.Forms;
using SD = System.Drawing;

namespace RevitMcpBridgeSetup
{
    static class Program
    {
        /// <summary>Starts the setup window.</summary>
        /// <returns>Nothing.</returns>
        [STAThread]
        static void Main()
        {
            WF.Application.EnableVisualStyles();
            WF.Application.SetCompatibleTextRenderingDefault(false);
            WF.Application.Run(new SetupForm());
        }
    }

    // One window: the Revit versions found, the installer's output, Uninstall / Install / Close.
    class SetupForm : WF.Form
    {
        static readonly SD.Color Page = SD.Color.FromArgb(247, 248, 250), Ink = SD.Color.FromArgb(42, 46, 48),
                                 Muted = SD.Color.FromArgb(95, 107, 115), Border = SD.Color.FromArgb(221, 226, 230),
                                 Brand = SD.Color.FromArgb(15, 76, 83), Good = SD.Color.FromArgb(46, 125, 50), Bad = SD.Color.FromArgb(179, 38, 30);
        readonly WF.Label versionsLabel, statusLabel;
        readonly WF.TextBox output;
        readonly WF.Button installButton, uninstallButton, closeButton;
        bool running;
        Process installerProcess;   // the running powershell.exe, so closing the window can stop it

        /// <summary>Builds the window and lists the Revit versions on this PC.</summary>
        public SetupForm()
        {
            Text = "Revit MCP Bridge · Setup";
            Font = new SD.Font("Segoe UI", 9.75f);
            BackColor = Page; ForeColor = Ink;
            FormBorderStyle = WF.FormBorderStyle.FixedSingle; MaximizeBox = false;
            StartPosition = WF.FormStartPosition.CenterScreen;
            ClientSize = new SD.Size(560, 420);
            try { Icon = SD.Icon.ExtractAssociatedIcon(WF.Application.ExecutablePath); }
            catch (Exception ex) { Debug.WriteLine("Setup icon: " + ex.Message); }

            var title = new WF.Label { Text = "Revit MCP Bridge", AutoSize = true, Location = new SD.Point(18, 14), ForeColor = Brand, Font = new SD.Font("Segoe UI Semibold", 15f) };
            var subtitle = new WF.Label { Text = "Lets Claude (or any MCP client) run C# scripts in the open Revit model.", AutoSize = true, Location = new SD.Point(20, 46), ForeColor = Muted };
            var warning = new WF.Label { Text = "Close Revit before installing.", AutoSize = true, Location = new SD.Point(20, 70), ForeColor = Ink, Font = new SD.Font("Segoe UI Semibold", 9.75f) };
            versionsLabel = new WF.Label { AutoSize = false, Location = new SD.Point(20, 98), Size = new SD.Size(520, 44), ForeColor = Ink };
            output = new WF.TextBox { Multiline = true, ReadOnly = true, ScrollBars = WF.ScrollBars.Vertical, Location = new SD.Point(20, 148), Size = new SD.Size(520, 196),
                                      BackColor = SD.Color.White, BorderStyle = WF.BorderStyle.FixedSingle, Font = new SD.Font("Consolas", 9f) };
            statusLabel = new WF.Label { AutoSize = false, Location = new SD.Point(20, 350), Size = new SD.Size(520, 20), ForeColor = Muted };
            uninstallButton = MakeButton("Uninstall", new SD.Point(20, 376), false);
            closeButton = MakeButton("Close", new SD.Point(330, 376), false);
            installButton = MakeButton("Install", new SD.Point(440, 376), true);
            // buttons: run the installer (install or uninstall) or close the window
            uninstallButton.Click += delegate { Run(true); };
            installButton.Click += delegate { Run(false); };
            closeButton.Click += delegate { Close(); };
            // closing while the installer runs: ask first, then stop it (a hung install must not trap the user)
            FormClosing += (sender, args) =>
            {
                if (!running) return;
                var answer = WF.MessageBox.Show(this, "The installer is still running. Stop it and close?", Text, WF.MessageBoxButtons.YesNo, WF.MessageBoxIcon.Warning);
                if (answer != WF.DialogResult.Yes) { args.Cancel = true; return; }
                StopInstaller();
            };
            Controls.AddRange(new WF.Control[] { title, subtitle, warning, versionsLabel, output, statusLabel, uninstallButton, closeButton, installButton });
            ShowVersions();
        }

        /// <summary>Flat button in the plugin's style.</summary>
        /// <param name="text">Caption.</param>
        /// <param name="location">Top-left corner.</param>
        /// <param name="primary">True for the main (filled) button.</param>
        /// <returns>The button.</returns>
        static WF.Button MakeButton(string text, SD.Point location, bool primary)
        {
            var button = new WF.Button { Text = text, Location = location, Size = new SD.Size(100, 32), FlatStyle = WF.FlatStyle.Flat,
                                         BackColor = primary ? Brand : SD.Color.White, ForeColor = primary ? SD.Color.White : Ink, Cursor = WF.Cursors.Hand };
            button.FlatAppearance.BorderColor = primary ? Brand : Border;
            return button;
        }

        /// <summary>Shows each Revit 2022+ found in the default install folder and whether the add-in is installed there.</summary>
        /// <returns>Nothing.</returns>
        void ShowVersions()
        {
            string autodesk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Autodesk");
            string addins = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Autodesk\Revit\Addins");
            var found = (Directory.Exists(autodesk) ? Directory.GetDirectories(autodesk) : new string[0])
                .Select(path => new { Path = path, Match = Regex.Match(Path.GetFileName(path), @"^Revit (?<year>\d{4})\z") })
                .Where(revit => revit.Match.Success && int.Parse(revit.Match.Groups["year"].Value) >= 2022 && File.Exists(Path.Combine(revit.Path, "RevitAPI.dll")))
                .Select(revit => revit.Match.Groups["year"].Value)
                .OrderBy(year => year)
                .Select(year => "Revit " + year + (File.Exists(Path.Combine(addins, year + @"\RevitMcpBridge.addin")) ? " (installed)" : ""))
                .ToArray();
            versionsLabel.Text = found.Length == 0 ? "No Revit 2022 or later found in " + autodesk + "." : "Found: " + string.Join(",  ", found);
            installButton.Enabled = found.Length > 0;
        }

        /// <summary>Extracts the embedded package to a temp folder and runs its Install.ps1 (install or uninstall) on a background thread.</summary>
        /// <param name="uninstall">True to remove the add-in from every Revit version.</param>
        /// <returns>Nothing; the result is shown in the window.</returns>
        void Run(bool uninstall)
        {
            running = true;
            installButton.Enabled = uninstallButton.Enabled = closeButton.Enabled = false;
            output.Clear();
            statusLabel.ForeColor = Muted;
            statusLabel.Text = uninstall ? "Uninstalling..." : "Installing (compiling for each Revit, about a minute)...";
            // background thread: extract, run the installer, clean the temp folder, then report on the UI thread
            var worker = new Thread(() =>
            {
                int exitCode;
                string tempDir = Path.Combine(Path.GetTempPath(), "RevitMcpBridgeSetup_" + Guid.NewGuid().ToString("N"));
                try
                {
                    ExtractPayload(tempDir);
                    exitCode = RunInstaller(Path.Combine(tempDir, "Install.ps1"), uninstall);
                }
                catch (Exception ex) { AppendLine("ERROR: " + ex.Message); exitCode = 1; }
                finally
                {
                    try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); }
                    catch (Exception ex) { AppendLine("(temp folder not removed: " + ex.Message + ")"); }
                }
                BeginInvoke((Action)(() => Finish(uninstall, exitCode)));
            });
            worker.IsBackground = true;
            worker.Start();
        }

        /// <summary>Writes the embedded payload.zip to a folder.</summary>
        /// <param name="tempDir">Destination folder (created).</param>
        /// <returns>Nothing; throws when the resource is missing or cannot be extracted.</returns>
        static void ExtractPayload(string tempDir)
        {
            Directory.CreateDirectory(tempDir);
            string zipPath = Path.Combine(tempDir, "payload.zip");
            using (var resource = typeof(SetupForm).Assembly.GetManifestResourceStream("payload.zip"))
            {
                if (resource == null) throw new InvalidOperationException("The setup has no package inside (payload.zip missing).");
                using (var file = File.Create(zipPath)) resource.CopyTo(file);
            }
            ZipFile.ExtractToDirectory(zipPath, tempDir);
            File.Delete(zipPath);
        }

        /// <summary>Runs Install.ps1 with Windows PowerShell and streams its output into the window.</summary>
        /// <param name="installScript">Full path of the extracted Install.ps1.</param>
        /// <param name="uninstall">True to pass -Uninstall.</param>
        /// <returns>The script's exit code (0 = all done).</returns>
        int RunInstaller(string installScript, bool uninstall)
        {
            var startInfo = new ProcessStartInfo("powershell.exe",
                "-NoProfile -ExecutionPolicy Bypass -File \"" + installScript + "\" -Quiet" + (uninstall ? " -Uninstall" : ""))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(installScript)
            };
            using (var process = new Process { StartInfo = startInfo })
            {
                // every output line (normal and error) goes to the window as it arrives
                process.OutputDataReceived += (sender, args) => { if (args.Data != null) AppendLine(args.Data); };
                process.ErrorDataReceived += (sender, args) => { if (args.Data != null) AppendLine(args.Data); };
                process.Start();
                installerProcess = process;
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                process.WaitForExit();
                installerProcess = null;
                return process.ExitCode;
            }
        }

        /// <summary>Stops the running installer and its child processes (window closed while it runs).</summary>
        /// <returns>Nothing; a failure is only written to the debug output (the window is closing).</returns>
        void StopInstaller()
        {
            var process = installerProcess;
            if (process == null) return;
            try { Process.Start(new ProcessStartInfo("taskkill.exe", "/PID " + process.Id + " /T /F") { CreateNoWindow = true, UseShellExecute = false }); }
            catch (Exception ex) { Debug.WriteLine("Stop installer: " + ex.Message); }
        }

        /// <summary>Adds one line to the output box (from any thread).</summary>
        /// <param name="line">The text.</param>
        /// <returns>Nothing.</returns>
        void AppendLine(string line)
        {
            if (InvokeRequired) { BeginInvoke((Action)(() => AppendLine(line))); return; }
            output.AppendText(line + Environment.NewLine);
        }

        /// <summary>Shows the result and re-enables the buttons.</summary>
        /// <param name="uninstall">Whether it was an uninstall.</param>
        /// <param name="exitCode">Exit code of Install.ps1.</param>
        /// <returns>Nothing.</returns>
        void Finish(bool uninstall, int exitCode)
        {
            running = false;
            bool ok = exitCode == 0;
            statusLabel.ForeColor = ok ? Good : Bad;
            statusLabel.Text = ok ? (uninstall ? "Uninstall finished (see above)." : "Installed. Open Revit: tab Claude > MCP > MCP Bridge.")
                                  : "Something failed (see above). Close Revit and try again.";
            uninstallButton.Enabled = closeButton.Enabled = true;
            ShowVersions();
        }
    }
}
