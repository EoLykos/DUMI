// Cronos Mods Installer: a small window that runs Install-CronosMods.ps1.
// Built with the C# compiler that ships with Windows (see build.ps1). No third-party packages.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace CronosModsInstaller
{
    static class Program
    {
        // Folder name Steam, Epic and GOG use for the game (the folder that holds "Cronos\").
        public const string GameFolderName = "Cronos. The New Dawn";
        // Path inside the game folder that proves it is the right install.
        public const string GameExeRelPath = @"Cronos\Binaries\Win64\Cronos-Win64-Shipping.exe";
        // Pinned UE4SS v4.0.0 release on GitHub, and the SHA-256 of its zip. The app downloads and checks this file.
        public const string CoreUrl = "https://github.com/UE4SS-RE/RE-UE4SS/releases/download/v4.0.0/UE4SS_v4.0.0.zip";
        public const string PinnedSha256 = "251AD0D1381A241750E036F5918CBF2B5D7EC58EBC608CB2DD09D459D0C81E45";

        public static readonly string AppDir = AppDomain.CurrentDomain.BaseDirectory;
        public static readonly string InstallerScript = Path.Combine(AppDir, "Install-CronosMods.ps1");
        public static readonly string DataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CronosModsInstaller");
        public static readonly string LogFile = Path.Combine(DataDir, "install.log");
        // Where the verified UE4SS zip is kept between installs.
        public static readonly string CoreCache = Path.Combine(DataDir, "downloads", "UE4SS_v4.0.0.zip");

        // Returns the path to a verified UE4SS zip. Downloads it when the cached copy is missing or does not match the pinned hash.
        public static async Task<string> EnsureCoreAsync(Action<string> log)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CoreCache));
            if (File.Exists(CoreCache) && string.Equals(MainForm.Sha256Hex(CoreCache), PinnedSha256, StringComparison.OrdinalIgnoreCase))
            {
                log("UE4SS 4.0.0 is already downloaded and verified.");
                return CoreCache;
            }

            log("Downloading UE4SS 4.0.0 from GitHub...");
            using (var client = MainForm.NewClient())
            {
                byte[] bytes = await client.GetByteArrayAsync(CoreUrl);
                File.WriteAllBytes(CoreCache, bytes);
            }
            string hash = MainForm.Sha256Hex(CoreCache);
            if (!string.Equals(hash, PinnedSha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(CoreCache);
                throw new Exception("The download's SHA-256 does not match the pinned value. Nothing was installed.");
            }
            log("Downloaded and verified (SHA-256 matches).");
            return CoreCache;
        }

        [STAThread]
        static void Main(string[] args)
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            if (args.Length > 0 && args[0] == "--selftest")
            {
                SelfTest();
                return;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }

        // Writes what the window would see to %TEMP%\cronos_selftest.txt. Used to check detection without clicking.
        static void SelfTest()
        {
            var sb = new StringBuilder();
            var found = GameFinder.FindAll();
            sb.AppendLine("game installs found: " + found.Count);
            foreach (var f in found) sb.AppendLine("  " + f);
            sb.AppendLine("installer script present: " + File.Exists(InstallerScript));
            try
            {
                string core = Program.EnsureCoreAsync(s => sb.AppendLine("  core: " + s)).Result;
                sb.AppendLine("core zip ready: " + core);
            }
            catch (Exception ex)
            {
                sb.AppendLine("core download failed: " + ex.Message);
            }
            try
            {
                var rel = MainForm.FetchLatestAsync().Result;
                sb.AppendLine("update check: tag " + rel.Tag + ", asset " + rel.AssetName + ", digest " + (rel.Digest ?? "none"));
            }
            catch (Exception ex)
            {
                sb.AppendLine("update check failed: " + ex.Message);
            }
            File.WriteAllText(Path.Combine(Path.GetTempPath(), "cronos_selftest.txt"), sb.ToString());
        }
    }

    // Finds game folders in the usual Steam, Epic and GOG locations.
    static class GameFinder
    {
        public static List<string> FindAll()
        {
            var roots = new List<string>();
            foreach (var c in SteamCandidates()) AddIfGame(roots, c);
            foreach (var c in EpicCandidates()) AddIfGame(roots, c);
            foreach (var c in GogCandidates()) AddIfGame(roots, c);
            return roots;
        }

        static void AddIfGame(List<string> roots, string candidate)
        {
            if (string.IsNullOrEmpty(candidate)) return;
            string full;
            try { full = Path.GetFullPath(candidate); }
            catch (Exception) { return; }
            if (!File.Exists(Path.Combine(full, Program.GameExeRelPath))) return;
            foreach (var r in roots)
            {
                if (string.Equals(r, full, StringComparison.OrdinalIgnoreCase)) return;
            }
            roots.Add(full);
        }

        static string ReadRegString(RegistryKey hive, string subKey, string name)
        {
            using (var key = hive.OpenSubKey(subKey))
            {
                if (key == null) return null;
                return key.GetValue(name) as string;
            }
        }

        static List<string> SteamCandidates()
        {
            var result = new List<string>();
            string steam = ReadRegString(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath")
                ?? ReadRegString(Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath");
            if (steam == null) return result;

            var libraries = new List<string> { steam };
            string vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdf))
            {
                foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                {
                    libraries.Add(m.Groups[1].Value.Replace("\\\\", "\\"));
                }
            }
            foreach (var lib in libraries)
            {
                result.Add(Path.Combine(lib, "steamapps", "common", Program.GameFolderName));
            }
            return result;
        }

        // Epic writes one .item manifest per installed game, with DisplayName and InstallLocation.
        static List<string> EpicCandidates()
        {
            var result = new List<string>();
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                @"Epic\EpicGamesLauncher\Data\Manifests");
            if (!Directory.Exists(dir)) return result;
            var ser = new JavaScriptSerializer();
            foreach (var file in Directory.GetFiles(dir, "*.item"))
            {
                try
                {
                    var d = ser.Deserialize<Dictionary<string, object>>(File.ReadAllText(file));
                    object name, location;
                    if (d.TryGetValue("DisplayName", out name) && d.TryGetValue("InstallLocation", out location)
                        && name != null && location != null
                        && name.ToString().IndexOf("Cronos", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        result.Add(location.ToString());
                        result.Add(Path.Combine(location.ToString(), Program.GameFolderName));
                    }
                }
                catch (Exception) { }
            }
            return result;
        }

        // GOG stores each game under this key with "gameName" and "path" values.
        static List<string> GogCandidates()
        {
            var result = new List<string>();
            using (var games = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games"))
            {
                if (games == null) return result;
                foreach (var sub in games.GetSubKeyNames())
                {
                    using (var g = games.OpenSubKey(sub))
                    {
                        if (g == null) continue;
                        string name = Convert.ToString(g.GetValue("gameName"));
                        string path = Convert.ToString(g.GetValue("path"));
                        bool match = (name != null && name.IndexOf("Cronos", StringComparison.OrdinalIgnoreCase) >= 0)
                            || (path != null && path.IndexOf("Cronos", StringComparison.OrdinalIgnoreCase) >= 0);
                        if (match && path != null)
                        {
                            result.Add(path);
                            result.Add(Path.Combine(path, Program.GameFolderName));
                        }
                    }
                }
            }
            return result;
        }
    }

    class ReleaseInfo
    {
        public string Tag;
        public string Published;
        public string AssetName;
        public string AssetUrl;
        public string Digest; // upper-case hex SHA-256 published by GitHub, or null
    }

    class MainForm : Form
    {
        readonly TextBox gameBox;
        readonly TextBox logBox;
        readonly Button standaloneButton;
        readonly Button uplusButton;
        readonly Button uninstallButton;
        readonly Button updateButton;
        readonly Button logButton;
        readonly Button chooseButton;
        string gameDir;

        public MainForm()
        {
            Text = "Darrow's UE4SS Mods Installer";
            ClientSize = new Size(640, 600);
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(480, 520);

            titleLabel = new Label { Text = "Darrow's UE4SS Mods Installer", Left = 12, Top = 10, Width = 616, Height = 34, Font = new Font("Segoe UI", 15f, FontStyle.Bold) };
            var gameLabel = new Label { Text = "Game folder:", Left = 12, Top = 52, Width = 90 };
            gameBox = new TextBox { Left = 105, Top = 49, Width = 420, ReadOnly = true, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            chooseButton = new Button { Text = "Choose...", Left = 535, Top = 47, Width = 90, Anchor = AnchorStyles.Top | AnchorStyles.Right };
            chooseButton.Click += delegate { ChooseFolder(); };

            standaloneButton = MakeButton("Install UE4SS + Infinite Ammo/Charges", 88, 0);
            standaloneButton.Click += async delegate { await InstallStandaloneAsync(); };

            uplusButton = MakeButton("Install Infinite Ammo/Charges only (UltraPlus)", 88, 1);
            uplusButton.Click += async delegate { await InstallUPlusAsync(); };

            uninstallButton = MakeButton("Uninstall", 88, 2);
            uninstallButton.Click += async delegate { await UninstallAsync(); };

            updateButton = MakeButton("Check for UE4SS update", 88, 3);
            updateButton.Click += async delegate { await CheckUpdateAsync(); };

            logButton = MakeButton("Open install log", 88, 4);
            logButton.Click += delegate { OpenLog(); };

            activityLabel = new Label { Text = "Activity:", Left = 12, Top = 282, Width = 100 };
            logBox = new TextBox
            {
                Left = 12, Top = 304, Width = 616, Height = 282, Multiline = true, ReadOnly = true,
                ScrollBars = ScrollBars.Vertical, Font = new Font("Consolas", 9f),
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right
            };

            Controls.AddRange(new Control[] {
                titleLabel, gameLabel, gameBox, chooseButton,
                standaloneButton, uplusButton, uninstallButton, updateButton, logButton,
                activityLabel, logBox
            });

            ApplyTheme();
            Shown += delegate { Initialize(); };
        }

        // Palette: navy-black background, dark violet panels, purple borders, cyan accents, lavender text.
        static readonly Color Bg = Color.FromArgb(0x0B, 0x0A, 0x1A);
        static readonly Color Panel = Color.FromArgb(0x1A, 0x10, 0x33);
        static readonly Color BorderColor = Color.FromArgb(0x9B, 0x5C, 0xFF);
        static readonly Color Accent = Color.FromArgb(0x2D, 0xD4, 0xFF);
        static readonly Color TextColor = Color.FromArgb(0xE6, 0xE1, 0xFF);
        static readonly Color Glow = Color.FromArgb(0x3B, 0x1E, 0x6B);

        Label titleLabel;
        Label activityLabel;

        void ApplyTheme()
        {
            BackColor = Bg;
            ForeColor = TextColor;
            foreach (Control c in Controls)
            {
                var b = c as Button;
                if (b != null)
                {
                    b.FlatStyle = FlatStyle.Flat;
                    b.BackColor = Panel;
                    b.ForeColor = TextColor;
                    b.FlatAppearance.BorderColor = BorderColor;
                    b.FlatAppearance.BorderSize = 1;
                    b.FlatAppearance.MouseOverBackColor = Glow;
                    b.FlatAppearance.MouseDownBackColor = Glow;
                    continue;
                }
                var tb = c as TextBox;
                if (tb != null)
                {
                    tb.BackColor = Panel;
                    tb.ForeColor = TextColor;
                    tb.BorderStyle = BorderStyle.FixedSingle;
                    continue;
                }
                c.BackColor = Bg;
                c.ForeColor = TextColor;
            }
            titleLabel.ForeColor = Accent;
            activityLabel.ForeColor = Accent;

            // The exe icon is set at build time (App\app.ico), so the window reuses it.
            try { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
            catch (Exception) { }
        }

        Button MakeButton(string text, int top, int index)
        {
            var b = new Button { Text = text, Left = 12, Top = top + index * 38, Width = 616, Height = 32, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            return b;
        }

        void Initialize()
        {
            if (!File.Exists(Program.InstallerScript))
            {
                Log("Install-CronosMods.ps1 is missing from this folder. Put the app back in its Installer folder.");
                SetBusy(false, false);
                return;
            }
            var found = GameFinder.FindAll();
            if (found.Count > 0)
            {
                gameDir = found[0];
                gameBox.Text = gameDir;
                Log("Found the game at " + gameDir);
                if (found.Count > 1)
                {
                    Log("More than one install was found. Using the first one. Use Choose... to pick another.");
                }
                SetBusy(false, true);
                return;
            }

            Log("Could not find the game automatically.");
            MessageBox.Show(this,
                "Could not find Cronos automatically. Pick the folder named \"Cronos. The New Dawn\" in your game library.",
                "Game not found", MessageBoxButtons.OK, MessageBoxIcon.Information);
            if (!ChooseFolder())
            {
                SetBusy(false, HasGame());
            }
        }

        // Returns true when a valid game folder was picked.
        bool ChooseFolder()
        {
            using (var dialog = new FolderBrowserDialog())
            {
                dialog.Description = "Select the \"Cronos. The New Dawn\" folder";
                if (gameDir != null) dialog.SelectedPath = gameDir;
                if (dialog.ShowDialog(this) != DialogResult.OK) return false;
                string picked = dialog.SelectedPath;
                if (!File.Exists(Path.Combine(picked, Program.GameExeRelPath)))
                {
                    MessageBox.Show(this,
                        "That folder does not contain Cronos\\Binaries\\Win64\\Cronos-Win64-Shipping.exe.\nSelect the folder named \"Cronos. The New Dawn\".",
                        "Wrong folder", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }
                gameDir = picked;
                gameBox.Text = gameDir;
                Log("Game folder set to " + gameDir);
                SetBusy(false, true);
                return true;
            }
        }

        void SetBusy(bool busy, bool gameKnown)
        {
            bool enabled = !busy && gameKnown;
            standaloneButton.Enabled = enabled;
            uplusButton.Enabled = enabled;
            uninstallButton.Enabled = enabled;
            updateButton.Enabled = !busy && gameKnown;
            chooseButton.Enabled = !busy;
            logButton.Enabled = !busy;
        }

        bool HasGame()
        {
            return gameDir != null;
        }

        void Log(string line)
        {
            if (InvokeRequired)
            {
                BeginInvoke(new Action<string>(AppendLine), line);
            }
            else
            {
                AppendLine(line);
            }
        }

        void AppendLine(string line)
        {
            logBox.AppendText(line + Environment.NewLine);
        }

        async Task<int> RunInstallerAsync(string arguments)
        {
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = "-NoProfile -ExecutionPolicy Bypass -File \"" + Program.InstallerScript + "\" " + arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true
            };
            using (var p = new Process { StartInfo = psi })
            {
                p.Start();
                p.StandardInput.Close();
                var outTask = Task.Run(() => Pump(p.StandardOutput));
                var errTask = Task.Run(() => Pump(p.StandardError));
                await Task.Run(() => p.WaitForExit());
                await outTask;
                await errTask;
                return p.ExitCode;
            }
        }

        void Pump(StreamReader reader)
        {
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                Log(line);
            }
        }

        string Common()
        {
            return "-GameDir \"" + gameDir + "\" -DataDir \"" + Program.DataDir + "\" -Yes";
        }

        async Task RunAndReport(string arguments)
        {
            SetBusy(true, true);
            try
            {
                int code = await RunInstallerAsync(arguments);
                Log(code == 0 ? "Done." : "Finished with an error (exit code " + code + "). The lines above say what happened.");
            }
            catch (Exception ex)
            {
                Log("Could not run the installer: " + ex.Message);
            }
            finally
            {
                SetBusy(false, HasGame());
            }
        }

        async Task InstallStandaloneAsync()
        {
            if (!HasGame()) return;
            var answer = MessageBox.Show(this,
                "Install UE4SS 4.0.0 and Infinite Ammo/Charges into:\n" + gameDir + "\n\n" +
                "Existing UE4SS files and settings are backed up first. Close the game before continuing.\n\nContinue?",
                "Install (UE4SS + mod)", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes) return;
            string core;
            try
            {
                core = await Program.EnsureCoreAsync(Log);
            }
            catch (Exception ex)
            {
                Log("Could not get UE4SS: " + ex.Message);
                Log("Check your internet connection, then try again. Nothing was installed.");
                return;
            }
            Log("Installing UE4SS + Infinite Ammo/Charges (standalone)...");
            await RunAndReport("-Edition Standalone -Action Install " + Common()
                + " -UE4SSZip \"" + core + "\" -ExpectedSha256 " + Program.PinnedSha256);
        }

        async Task InstallUPlusAsync()
        {
            if (!HasGame()) return;
            var answer = MessageBox.Show(this,
                "Copy Infinite Ammo/Charges and its mods.txt line into:\n" + gameDir + "\n\n" +
                "UE4SS itself is not touched. Use this only when UltraPlus already installed UE4SS.\n\nContinue?",
                "Install (UltraPlus)", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes) return;
            Log("Installing Infinite Ammo/Charges (UltraPlus edition)...");
            await RunAndReport("-Edition UPlus -Action Install " + Common());
        }

        // Uninstall restores the newest install backup. Its type decides what the prompt offers.
        async Task UninstallAsync()
        {
            if (!HasGame()) return;
            string last = LastInstallEdition();

            if (last == null)
            {
                var none = MessageBox.Show(this,
                    "No install backup was found. Remove only the Infinite Ammo/Charges files? UE4SS stays in place.",
                    "Uninstall", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (none != DialogResult.Yes) return;
                await RunAndReport("-Edition Standalone -Action RemoveMod " + Common());
                return;
            }

            if (last == "UPlus")
            {
                var u = MessageBox.Show(this,
                    "Restore the mod files and mods.txt to how they were before the last U+ install.\n" +
                    "UE4SS itself is not changed.\n\nContinue?",
                    "Uninstall (U+ edition)", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (u != DialogResult.Yes) return;
                Log("Restoring the last U+ install backup...");
                await RunAndReport("-Action Uninstall " + Common());
                return;
            }

            var answer = MessageBox.Show(this,
                "Yes: restore everything from the last standalone install backup. If UE4SS was not installed before, the whole ue4ss folder is removed.\n" +
                "No: remove only the mod files. UE4SS stays in place.\n" +
                "Cancel: do nothing.",
                "Uninstall (standalone)", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (answer == DialogResult.Cancel) return;
            if (answer == DialogResult.Yes)
            {
                Log("Restoring the last standalone install backup...");
                await RunAndReport("-Action Uninstall " + Common());
            }
            else
            {
                Log("Removing the mod only...");
                await RunAndReport("-Edition Standalone -Action RemoveMod " + Common());
            }
        }

        // "Standalone" or "UPlus" for the newest install backup that has not been restored yet, or null.
        static string LastInstallEdition()
        {
            string backups = Path.Combine(Program.DataDir, "backups");
            if (!Directory.Exists(backups)) return null;
            string best = null;
            foreach (var dir in Directory.GetDirectories(backups))
            {
                string name = Path.GetFileName(dir);
                if (name.EndsWith("_Standalone", StringComparison.Ordinal) || name.EndsWith("_UPlus", StringComparison.Ordinal))
                {
                    if (best == null || string.CompareOrdinal(name, best) > 0) best = name;
                }
            }
            if (best == null) return null;
            return best.EndsWith("_UPlus", StringComparison.Ordinal) ? "UPlus" : "Standalone";
        }

        async Task CheckUpdateAsync()
        {
            SetBusy(true, HasGame());
            try
            {
                Log("Checking GitHub for the latest UE4SS release...");
                var rel = await FetchLatestAsync();
                Log("Latest release: " + rel.Tag + " (published " + rel.Published + ")");
                if (rel.Tag == "v4.0.0") Log("This is the version the installer pins.");

                string hashNote = rel.Digest != null
                    ? "GitHub SHA-256: " + rel.Digest
                    : "GitHub did not publish a SHA-256 for this file. The app shows the downloaded hash to compare.";
                var answer = MessageBox.Show(this,
                    "Download " + rel.Tag + " (" + rel.AssetName + ") and install it as the standalone UE4SS core?\n\n" + hashNote,
                    "UE4SS update", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (answer != DialogResult.Yes)
                {
                    Log("No change made.");
                    return;
                }

                string dir = Path.Combine(Program.DataDir, "downloads");
                Directory.CreateDirectory(dir);
                string zipPath = Path.Combine(dir, rel.AssetName);
                Log("Downloading " + rel.AssetName + "...");
                using (var client = NewClient())
                {
                    byte[] bytes = await client.GetByteArrayAsync(rel.AssetUrl);
                    File.WriteAllBytes(zipPath, bytes);
                }
                string hash = Sha256Hex(zipPath);
                Log("Downloaded SHA-256: " + hash);

                if (rel.Digest != null)
                {
                    if (!string.Equals(rel.Digest, hash, StringComparison.OrdinalIgnoreCase))
                    {
                        Log("The download does not match GitHub's SHA-256. Nothing was installed. Delete " + zipPath + ".");
                        return;
                    }
                }
                else
                {
                    var confirm = MessageBox.Show(this,
                        "Compare this SHA-256 with the release page before installing:\n\n" + hash + "\n\nInstall it?",
                        "Confirm hash", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                    if (confirm != DialogResult.Yes)
                    {
                        Log("Not installed.");
                        return;
                    }
                }

                if (!HasGame()) return;
                Log("Installing " + rel.Tag + " (standalone)...");
                await RunAndReportAfterUpdate(zipPath, hash);
            }
            catch (Exception ex)
            {
                Log("Update check failed: " + ex.Message);
            }
            finally
            {
                SetBusy(false, HasGame());
            }
        }

        async Task RunAndReportAfterUpdate(string zipPath, string hash)
        {
            try
            {
                int code = await RunInstallerAsync("-Edition Standalone -Action Install " + Common()
                    + " -UE4SSZip \"" + zipPath + "\" -ExpectedSha256 " + hash);
                Log(code == 0 ? "Update installed." : "Finished with an error (exit code " + code + ").");
            }
            catch (Exception ex)
            {
                Log("Could not run the installer: " + ex.Message);
            }
        }

        void OpenLog()
        {
            if (!File.Exists(Program.LogFile))
            {
                Log("No install log yet. It is created on the first install.");
                return;
            }
            Process.Start("notepad.exe", "\"" + Program.LogFile + "\"");
        }

        public static HttpClient NewClient()
        {
            var client = new HttpClient();
            client.DefaultRequestHeaders.UserAgent.ParseAdd("CronosModsInstaller");
            return client;
        }

        public static async Task<ReleaseInfo> FetchLatestAsync()
        {
            using (var client = NewClient())
            {
                string json = await client.GetStringAsync("https://api.github.com/repos/UE4SS-RE/RE-UE4SS/releases/latest");
                var ser = new JavaScriptSerializer();
                var d = ser.Deserialize<Dictionary<string, object>>(json);
                var info = new ReleaseInfo
                {
                    Tag = Convert.ToString(d["tag_name"]),
                    Published = Convert.ToString(d["published_at"])
                };
                // JavaScriptSerializer returns ArrayList or object[] depending on the input, so use IEnumerable.
                foreach (object o in (System.Collections.IEnumerable)d["assets"])
                {
                    var a = (Dictionary<string, object>)o;
                    string name = Convert.ToString(a["name"]);
                    if (name.StartsWith("UE4SS_v", StringComparison.Ordinal) && name.EndsWith(".zip", StringComparison.Ordinal))
                    {
                        info.AssetName = name;
                        info.AssetUrl = Convert.ToString(a["browser_download_url"]);
                        object digest;
                        if (a.TryGetValue("digest", out digest) && digest != null)
                        {
                            info.Digest = Convert.ToString(digest).Replace("sha256:", "").ToUpperInvariant();
                        }
                        break;
                    }
                }
                if (info.AssetName == null) throw new Exception("The latest release has no UE4SS_v*.zip file.");
                return info;
            }
        }

        public static string Sha256Hex(string path)
        {
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(path))
            {
                return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "");
            }
        }
    }
}
