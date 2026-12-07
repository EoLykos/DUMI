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
        public const string ScriptName = "Install-CronosMods.ps1";
        // DUMI_DATA_DIR is for testing only. Normally this is %LOCALAPPDATA%\CronosModsInstaller.
        public static readonly string DataDir = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DUMI_DATA_DIR"))
            ? Environment.GetEnvironmentVariable("DUMI_DATA_DIR")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CronosModsInstaller");
        public static readonly string LogFile = Path.Combine(DataDir, "install.log");
        // Where the verified UE4SS zip is kept between installs.
        public static readonly string CoreCache = Path.Combine(DataDir, "downloads", "UE4SS_v4.0.0.zip");

        // Returns the path to the installer script. The script is stored inside this exe and written to
        // %LOCALAPPDATA%\CronosModsInstaller\bin before each run (the write is skipped when the file is already identical).
        // A development build without the embedded copy uses a script next to the exe instead.
        public static string EnsureScript()
        {
            byte[] bytes = null;
            using (Stream s = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream(ScriptName))
            {
                if (s != null)
                {
                    using (var ms = new MemoryStream())
                    {
                        s.CopyTo(ms);
                        bytes = ms.ToArray();
                    }
                }
            }
            if (bytes == null)
            {
                string beside = Path.Combine(AppDir, ScriptName);
                if (!File.Exists(beside))
                    throw new FileNotFoundException("The installer script is not built into this app and was not found next to it.");
                return beside;
            }
            string dir = Path.Combine(DataDir, "bin");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, ScriptName);
            bool same = false;
            if (File.Exists(path))
            {
                same = string.Equals(PayloadSource.Sha256OfBytes(File.ReadAllBytes(path)),
                                     PayloadSource.Sha256OfBytes(bytes), StringComparison.Ordinal);
            }
            if (!same) File.WriteAllBytes(path, bytes);
            return path;
        }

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
            // DUMI_SOURCE points the mod list at a local folder (a copy of Installer\payload) for testing.
            string sourceOverride = Environment.GetEnvironmentVariable("DUMI_SOURCE");
            if (!string.IsNullOrEmpty(sourceOverride)) PayloadSource.Base = sourceOverride;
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
            try { sb.AppendLine("installer script ready: " + EnsureScript()); }
            catch (Exception ex) { sb.AppendLine("installer script failed: " + ex.Message); }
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
            try
            {
                sb.AppendLine("mod source: " + PayloadSource.Base);
                var m = PayloadSource.LoadManifestAsync(s => sb.AppendLine("  " + s)).Result;
                sb.AppendLine("mods listed: " + m.Mods.Count);
                foreach (var mod in m.Mods) sb.AppendLine("  " + mod.Id + " " + mod.Version + " (" + mod.Files.Count + " files)");
            }
            catch (Exception ex)
            {
                sb.AppendLine("mod list failed: " + ex.GetBaseException().Message);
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

    class ManifestFile
    {
        public string Path;   // relative to the payload folder, with forward slashes, for example ue4ss/Mods/Name/Scripts/main.lua
        public string Sha256; // upper-case hex
        public long Size;
    }

    class ModInfo
    {
        public string Id;
        public string Name;
        public string Version;
        public string Summary;
        public string Description;
        public List<ManifestFile> Files = new List<ManifestFile>();

        // This is the text the checkbox list shows.
        public override string ToString() { return Name + "  -  " + Summary; }
    }

    class Manifest
    {
        public List<ManifestFile> Core = new List<ManifestFile>();
        public List<ModInfo> Mods = new List<ModInfo>();
        public bool FromCache;
    }

    // Reads the mod list (manifest.json) and the mod files from GitHub, or from a local folder for testing.
    // Nothing is trusted until it is checked: paths must stay inside ue4ss\, files must be small text files,
    // and every file's SHA-256 must match the manifest before anything is written for the installer.
    static class PayloadSource
    {
        public const string DefaultBase = "https://raw.githubusercontent.com/EoLykos/DUMI/main/Installer/payload";
        public static string Base = DefaultBase;

        const string CoreSettingsPath = "ue4ss/UE4SS-settings.ini";
        const int MaxManifestBytes = 1024 * 1024;
        const long MaxFileBytes = 2L * 1024 * 1024;
        const long MaxTotalBytes = 10L * 1024 * 1024;
        static readonly string[] AllowedExtensions = { ".lua", ".txt", ".ini" };
        static readonly Regex IdRx = new Regex("^[A-Za-z0-9_-]{1,64}$");
        static readonly Regex SegmentRx = new Regex("^[A-Za-z0-9_.-]{1,100}$");
        static readonly Regex ReservedRx = new Regex("^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])$", RegexOptions.IgnoreCase);
        static readonly Regex HashRx = new Regex("^[A-F0-9]{64}$");

        static string CacheDir { get { return Path.Combine(Program.DataDir, "cache"); } }
        public static string StageDir { get { return Path.Combine(Program.DataDir, "payload"); } }

        static bool IsRemote()
        {
            return Base.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        }

        static async Task<byte[]> ReadBytesAsync(string rel, long maxBytes)
        {
            if (Base.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                throw new Exception("Only https addresses are allowed for the mod source.");
            if (IsRemote())
            {
                string url = Base.TrimEnd('/') + "/" + rel;
                using (var client = MainForm.NewClient())
                {
                    client.Timeout = TimeSpan.FromSeconds(30);
                    using (var resp = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
                    {
                        if (!resp.IsSuccessStatusCode)
                            throw new Exception("Could not download " + rel + " (HTTP " + (int)resp.StatusCode + "). The file may not be uploaded yet.");
                        long? length = resp.Content.Headers.ContentLength;
                        if (length.HasValue && length.Value > maxBytes)
                            throw new Exception(rel + " is larger than the allowed size.");
                        byte[] data = await resp.Content.ReadAsByteArrayAsync();
                        if (data.Length > maxBytes) throw new Exception(rel + " is larger than the allowed size.");
                        return data;
                    }
                }
            }

            string root = Path.GetFullPath(Base).TrimEnd('\\') + "\\";
            string full = Path.GetFullPath(Path.Combine(root, rel.Replace('/', '\\')));
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new Exception("The path " + rel + " points outside the mod source.");
            var fi = new FileInfo(full);
            if (!fi.Exists) throw new FileNotFoundException("Not found: " + rel);
            if (fi.Length > maxBytes) throw new Exception(rel + " is larger than the allowed size.");
            return File.ReadAllBytes(full);
        }

        public static string Sha256OfBytes(byte[] data)
        {
            using (var sha = SHA256.Create())
            {
                return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "");
            }
        }

        static bool Matches(byte[] data, ManifestFile f)
        {
            return data.LongLength == f.Size
                && string.Equals(Sha256OfBytes(data), f.Sha256, StringComparison.OrdinalIgnoreCase);
        }

        static object Field(Dictionary<string, object> d, string key)
        {
            object v;
            if (!d.TryGetValue(key, out v) || v == null) throw new Exception("The mod list is missing '" + key + "'.");
            return v;
        }

        static string Text(Dictionary<string, object> d, string key, int maxLength)
        {
            string s = Convert.ToString(Field(d, key));
            if (s.Length == 0 || s.Length > maxLength) throw new Exception("The mod list has a bad '" + key + "' value.");
            return s;
        }

        static List<Dictionary<string, object>> Items(object o)
        {
            var list = new List<Dictionary<string, object>>();
            var e = o as System.Collections.IEnumerable;
            if (e == null || o is string) throw new Exception("The mod list has a bad entry.");
            foreach (object x in e)
            {
                var dd = x as Dictionary<string, object>;
                if (dd == null) throw new Exception("The mod list has a bad entry.");
                list.Add(dd);
            }
            return list;
        }

        static void CheckPath(string path, string prefix, bool exact)
        {
            bool prefixOk = exact ? string.Equals(path, prefix, StringComparison.Ordinal)
                                  : path.StartsWith(prefix, StringComparison.Ordinal);
            if (!prefixOk) throw new Exception("The mod list has a file in an unexpected place: " + path);
            foreach (string seg in path.Split('/'))
            {
                if (seg == "." || seg == ".." || seg.EndsWith(".", StringComparison.Ordinal) || !SegmentRx.IsMatch(seg)
                    || ReservedRx.IsMatch(Path.GetFileNameWithoutExtension(seg)))
                    throw new Exception("The mod list has an unsafe file path: " + path);
            }
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (Array.IndexOf(AllowedExtensions, ext) < 0)
                throw new Exception("The mod list has a file type that is not allowed: " + path);
        }

        static ManifestFile ParseFile(Dictionary<string, object> d, string prefix, bool exact)
        {
            var f = new ManifestFile();
            f.Path = Convert.ToString(Field(d, "path"));
            f.Sha256 = Convert.ToString(Field(d, "sha256")).ToUpperInvariant();
            f.Size = Convert.ToInt64(Field(d, "size"));
            CheckPath(f.Path, prefix, exact);
            if (!HashRx.IsMatch(f.Sha256)) throw new Exception("The mod list has a bad SHA-256 for " + f.Path);
            if (f.Size <= 0 || f.Size > MaxFileBytes) throw new Exception("The mod list has a bad size for " + f.Path);
            return f;
        }

        public static Manifest Parse(byte[] data)
        {
            string json = Encoding.UTF8.GetString(data).TrimStart('\uFEFF');
            var ser = new JavaScriptSerializer();
            var root = ser.Deserialize<Dictionary<string, object>>(json);
            if (root == null) throw new Exception("The mod list is empty.");
            if (Convert.ToInt32(Field(root, "schema")) != 1)
                throw new Exception("The mod list uses a newer format than this app understands. Please get the latest app.");

            var m = new Manifest();
            var core = Field(root, "core") as Dictionary<string, object>;
            if (core == null) throw new Exception("The mod list has a bad 'core' section.");
            foreach (var f in Items(Field(core, "files"))) m.Core.Add(ParseFile(f, CoreSettingsPath, true));

            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var md in Items(Field(root, "mods")))
            {
                var mod = new ModInfo();
                mod.Id = Convert.ToString(Field(md, "id"));
                if (!IdRx.IsMatch(mod.Id)) throw new Exception("The mod list has a bad mod id: " + mod.Id);
                if (!ids.Add(mod.Id)) throw new Exception("The mod list has the mod " + mod.Id + " twice.");
                mod.Name = Text(md, "name", 80);
                mod.Version = Text(md, "version", 40);
                mod.Summary = Text(md, "summary", 200);
                mod.Description = Text(md, "description", 4000);
                string prefix = "ue4ss/Mods/" + mod.Id + "/";
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var fd in Items(Field(md, "files")))
                {
                    var f = ParseFile(fd, prefix, false);
                    if (!seen.Add(f.Path)) throw new Exception("The mod list has the file " + f.Path + " twice.");
                    mod.Files.Add(f);
                }
                if (mod.Files.Count == 0) throw new Exception("The mod " + mod.Id + " has no files.");
                m.Mods.Add(mod);
            }
            return m;
        }

        // Loads the mod list. If it cannot be reached, the copy saved after the last successful load is used.
        public static async Task<Manifest> LoadManifestAsync(Action<string> log)
        {
            byte[] data = null;
            bool cached = false;
            string cachePath = Path.Combine(CacheDir, "manifest.json");
            try
            {
                data = await ReadBytesAsync("manifest.json", MaxManifestBytes);
            }
            catch (Exception ex)
            {
                if (!File.Exists(cachePath)) throw;
                log("Could not reach the mod list (" + ex.Message + "). Using the copy saved from the last time.");
                data = File.ReadAllBytes(cachePath);
                cached = true;
            }
            Manifest m = Parse(data);
            if (!cached)
            {
                Directory.CreateDirectory(CacheDir);
                File.WriteAllBytes(cachePath, data);
            }
            m.FromCache = cached;
            return m;
        }

        // Downloads the files for the chosen mods (and the UE4SS settings file when includeCore is true), checks every
        // one against its SHA-256, and only then writes them into a fresh staging folder. Returns that folder.
        // Verified files are kept in a cache named by hash, so a repeat install works offline.
        public static async Task<string> StageAsync(Manifest m, IList<string> modIds, bool includeCore, Action<string> log)
        {
            var wanted = new List<ManifestFile>();
            if (includeCore) wanted.AddRange(m.Core);
            foreach (string id in modIds)
            {
                ModInfo mod = null;
                foreach (var candidate in m.Mods) { if (candidate.Id == id) { mod = candidate; break; } }
                if (mod == null) throw new Exception("The mod " + id + " is not in the mod list.");
                wanted.AddRange(mod.Files);
            }
            long total = 0;
            foreach (var f in wanted) total += f.Size;
            if (total > MaxTotalBytes) throw new Exception("The chosen mods are larger than the allowed total size.");

            var verified = new List<KeyValuePair<string, byte[]>>();
            foreach (var f in wanted)
            {
                byte[] data = null;
                string cacheFile = Path.Combine(CacheDir, f.Sha256 + ".bin");
                if (File.Exists(cacheFile))
                {
                    byte[] c = File.ReadAllBytes(cacheFile);
                    if (Matches(c, f)) data = c;
                }
                if (data == null)
                {
                    log("Downloading " + f.Path + "...");
                    byte[] d = await ReadBytesAsync(f.Path, MaxFileBytes);
                    if (!Matches(d, f))
                        throw new Exception(f.Path + " does not match its SHA-256 in the mod list.");
                    Directory.CreateDirectory(CacheDir);
                    File.WriteAllBytes(cacheFile, d);
                    data = d;
                }
                verified.Add(new KeyValuePair<string, byte[]>(f.Path, data));
            }

            string stage = StageDir;
            if (Directory.Exists(stage)) Directory.Delete(stage, true);
            foreach (var kv in verified)
            {
                string target = Path.Combine(stage, kv.Key.Replace('/', '\\'));
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                File.WriteAllBytes(target, kv.Value);
            }
            log("All " + verified.Count + " file(s) downloaded and verified.");
            return stage;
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
        readonly Button removeButton;
        readonly Button removeEverythingButton;
        readonly CheckedListBox modList;
        readonly TextBox detailsBox;
        Label modsLabel;
        Manifest manifest;
        bool busyNow;
        bool gameKnownNow;
        string gameDir;

        public MainForm()
        {
            Text = "Darrow's UE4SS Mods Installer";
            ClientSize = new Size(640, 780);
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(480, 700);

            titleLabel = new Label { Text = "Darrow's UE4SS Mods Installer", Left = 12, Top = 10, Width = 616, Height = 34, Font = new Font("Segoe UI", 15f, FontStyle.Bold) };
            var gameLabel = new Label { Text = "Game folder:", Left = 12, Top = 52, Width = 90 };
            gameBox = new TextBox { Left = 105, Top = 49, Width = 420, ReadOnly = true, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            chooseButton = new Button { Text = "Choose...", Left = 535, Top = 47, Width = 90, Anchor = AnchorStyles.Top | AnchorStyles.Right };
            chooseButton.Click += delegate { ChooseFolder(); };

            modsLabel = new Label { Text = "Mods: tick the ones you want", Left = 12, Top = 84, Width = 616 };
            modList = new CheckedListBox
            {
                Left = 12, Top = 106, Width = 616, Height = 104, CheckOnClick = true, IntegralHeight = false,
                HorizontalScrollbar = true,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            modList.SelectedIndexChanged += delegate { ShowDetails(); };
            modList.ItemCheck += delegate { BeginInvoke(new Action(UpdateButtons)); };
            detailsBox = new TextBox
            {
                Left = 12, Top = 214, Width = 616, Height = 84, Multiline = true, ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                Text = "Click a mod to read what it does.",
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };

            standaloneButton = MakeButton("Install UE4SS + selected mods", 308, 0);
            standaloneButton.Click += async delegate { await InstallStandaloneAsync(); };

            uplusButton = MakeButton("Install selected mods only (UE4SS already installed, such as by UltraPlus)", 308, 1);
            uplusButton.Click += async delegate { await InstallUPlusAsync(); };

            removeButton = MakeButton("Remove selected mods", 308, 2);
            removeButton.Click += async delegate { await RemoveSelectedAsync(); };

            removeEverythingButton = MakeButton("Remove everything (UE4SS and all mods)", 308, 3);
            removeEverythingButton.Click += async delegate { await RemoveEverythingAsync(); };

            uninstallButton = MakeButton("Undo the last install or removal (restore the backup)", 308, 4);
            uninstallButton.Click += async delegate { await UninstallAsync(); };

            updateButton = MakeButton("Check for UE4SS update", 308, 5);
            updateButton.Click += async delegate { await CheckUpdateAsync(); };

            logButton = MakeButton("Open install log", 308, 6);
            logButton.Click += delegate { OpenLog(); };

            activityLabel = new Label { Text = "Activity:", Left = 12, Top = 580, Width = 100 };
            logBox = new TextBox
            {
                Left = 12, Top = 602, Width = 616, Height = 168, Multiline = true, ReadOnly = true,
                ScrollBars = ScrollBars.Vertical, Font = new Font("Consolas", 9f),
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right
            };

            Controls.AddRange(new Control[] {
                titleLabel, gameLabel, gameBox, chooseButton,
                modsLabel, modList, detailsBox,
                standaloneButton, uplusButton, removeButton, removeEverythingButton, uninstallButton, updateButton, logButton,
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
                var lb = c as ListBox;
                if (lb != null)
                {
                    lb.BackColor = Panel;
                    lb.ForeColor = TextColor;
                    lb.BorderStyle = BorderStyle.FixedSingle;
                    continue;
                }
                c.BackColor = Bg;
                c.ForeColor = TextColor;
            }
            titleLabel.ForeColor = Accent;
            activityLabel.ForeColor = Accent;
            modsLabel.ForeColor = Accent;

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
            var loading = LoadModsAsync();
            try
            {
                Program.EnsureScript();
            }
            catch (Exception ex)
            {
                Log("Could not prepare the installer script: " + ex.Message);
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
            busyNow = busy;
            gameKnownNow = gameKnown;
            UpdateButtons();
        }

        // Install and remove need a game folder, a loaded mod list, and at least one ticked mod.
        void UpdateButtons()
        {
            bool enabled = !busyNow && gameKnownNow;
            bool picked = manifest != null && modList.CheckedItems.Count > 0;
            standaloneButton.Enabled = enabled && picked;
            uplusButton.Enabled = enabled && picked;
            removeButton.Enabled = enabled && picked;
            removeEverythingButton.Enabled = enabled;
            uninstallButton.Enabled = enabled;
            updateButton.Enabled = enabled && manifest != null;
            chooseButton.Enabled = !busyNow;
            logButton.Enabled = !busyNow;
            modList.Enabled = !busyNow;
        }

        List<string> CheckedIds()
        {
            var ids = new List<string>();
            foreach (object o in modList.CheckedItems) ids.Add(((ModInfo)o).Id);
            return ids;
        }

        string CheckedNames()
        {
            var names = new List<string>();
            foreach (object o in modList.CheckedItems) names.Add("  " + ((ModInfo)o).Name);
            return string.Join("\n", names.ToArray());
        }

        static string IdsArg(List<string> ids)
        {
            // Ids are checked against [A-Za-z0-9_-] when the list is loaded, so this is safe inside quotes.
            return " -Mods \"" + string.Join(",", ids.ToArray()) + "\"";
        }

        void ShowDetails()
        {
            var mod = modList.SelectedItem as ModInfo;
            if (mod == null) return;
            detailsBox.Text = mod.Name + "  (version " + mod.Version + ")\r\n\r\n" + mod.Description;
        }

        async Task LoadModsAsync()
        {
            Log("Loading the mod list from " + PayloadSource.Base + " ...");
            try
            {
                manifest = await PayloadSource.LoadManifestAsync(Log);
                modList.Items.Clear();
                foreach (var m in manifest.Mods) modList.Items.Add(m, false);
                Log(manifest.Mods.Count + " mod(s) available." + (manifest.FromCache ? " (saved copy)" : ""));
            }
            catch (Exception ex)
            {
                manifest = null;
                Log("Could not load the mod list: " + ex.GetBaseException().Message);
                Log("Check your internet connection and restart the app. You can still use the undo and log buttons.");
            }
            UpdateButtons();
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
                Arguments = "-NoProfile -ExecutionPolicy Bypass -File \"" + Program.EnsureScript() + "\" " + arguments,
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
            if (!HasGame() || manifest == null) return;
            var ids = CheckedIds();
            if (ids.Count == 0) return;
            var answer = MessageBox.Show(this,
                "Install UE4SS 4.0.0 and these mods into:\n" + gameDir + "\n\n" + CheckedNames() + "\n\n" +
                "Existing UE4SS files and settings are backed up first. Close the game before continuing.\n\nContinue?",
                "Install (UE4SS + mods)", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes) return;
            SetBusy(true, true);
            string core, stage;
            try
            {
                core = await Program.EnsureCoreAsync(Log);
                stage = await PayloadSource.StageAsync(manifest, ids, true, Log);
            }
            catch (Exception ex)
            {
                Log("Could not download everything: " + ex.GetBaseException().Message);
                Log("Check your internet connection, then try again. Nothing was installed.");
                SetBusy(false, HasGame());
                return;
            }
            Log("Installing UE4SS + the selected mods (standalone)...");
            await RunAndReport("-Edition Standalone -Action Install " + Common() + IdsArg(ids)
                + " -PayloadDir \"" + stage + "\""
                + " -UE4SSZip \"" + core + "\" -ExpectedSha256 " + Program.PinnedSha256);
        }

        async Task InstallUPlusAsync()
        {
            if (!HasGame() || manifest == null) return;
            var ids = CheckedIds();
            if (ids.Count == 0) return;
            var answer = MessageBox.Show(this,
                "Copy these mods and their mods.txt lines into:\n" + gameDir + "\n\n" + CheckedNames() + "\n\n" +
                "UE4SS itself is not touched. Use this only when UE4SS is already installed, for example by UltraPlus.\n\nContinue?",
                "Install (mods only)", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes) return;
            SetBusy(true, true);
            string stage;
            try
            {
                stage = await PayloadSource.StageAsync(manifest, ids, false, Log);
            }
            catch (Exception ex)
            {
                Log("Could not download the mods: " + ex.GetBaseException().Message);
                Log("Check your internet connection, then try again. Nothing was installed.");
                SetBusy(false, HasGame());
                return;
            }
            Log("Installing the selected mods (UltraPlus edition)...");
            await RunAndReport("-Edition UPlus -Action Install " + Common() + IdsArg(ids)
                + " -PayloadDir \"" + stage + "\"");
        }

        async Task RemoveSelectedAsync()
        {
            if (!HasGame()) return;
            var ids = CheckedIds();
            if (ids.Count == 0) return;
            var answer = MessageBox.Show(this,
                "Remove these mods from:\n" + gameDir + "\n\n" + CheckedNames() + "\n\n" +
                "A copy of each mod is kept in the backup folder. UE4SS and other mods stay in place. Close the game before continuing.\n\nContinue?",
                "Remove mods", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes) return;
            Log("Removing the selected mods...");
            await RunAndReport("-Edition Standalone -Action RemoveMod " + Common() + IdsArg(ids));
        }

        // Removes every mod in the mod list. Used by the "no backup" and "remove only the mods" choices of the undo button.
        async Task RemoveAllListedAsync()
        {
            if (manifest == null)
            {
                Log("The mod list is not loaded, so I cannot tell which mods to remove. Tick the mods and use \"Remove selected mods\".");
                return;
            }
            var ids = new List<string>();
            foreach (var m in manifest.Mods) ids.Add(m.Id);
            await RunAndReport("-Edition Standalone -Action RemoveMod " + Common() + IdsArg(ids));
        }

        // Removes UE4SS (any version or layout the installer knows) and every mod inside it. Two steps: first a look-only
        // pass that lists what it found in the Activity box, then a confirmation. A full backup is made before anything
        // is deleted, and the Undo button restores it.
        async Task RemoveEverythingAsync()
        {
            if (!HasGame()) return;
            SetBusy(true, true);
            int code;
            try
            {
                Log("Looking for UE4SS in the game folder...");
                code = await RunInstallerAsync("-Action Detect " + Common());
            }
            catch (Exception ex)
            {
                Log("Could not look for UE4SS: " + ex.Message);
                SetBusy(false, HasGame());
                return;
            }
            SetBusy(false, HasGame());
            if (code == 4)
            {
                Log("There is nothing to remove: no UE4SS install was found.");
                return;
            }
            if (code != 0)
            {
                Log("Looking for UE4SS failed (exit code " + code + "). The lines above say what happened.");
                return;
            }

            var answer = MessageBox.Show(this,
                "This removes UE4SS and ALL mods inside it, including mods that were not installed by this app.\n\n" +
                "What was found is listed in the Activity box. Read it first.\n\n" +
                "A backup is made before anything is deleted, and \"Undo\" restores it. Pak mods and the game files are not touched.\n" +
                "Mods that need UE4SS (for example UltraPlus) stop working until UE4SS is back.\n\n" +
                "Close the game first. Remove everything?",
                "Remove everything", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes)
            {
                Log("No change made.");
                return;
            }
            Log("Removing UE4SS and all its mods...");
            await RunAndReport("-Action RemoveAll " + Common());
        }

        // Uninstall restores the newest install backup. Its type decides what the prompt offers.
        async Task UninstallAsync()
        {
            if (!HasGame()) return;
            string last = LastInstallEdition();

            if (last == "RemoveAll")
            {
                var r = MessageBox.Show(this,
                    "Put back everything that \"Remove everything\" took out: UE4SS and all its mods.\n\nContinue?",
                    "Undo (remove everything)", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (r != DialogResult.Yes) return;
                Log("Restoring what \"Remove everything\" removed...");
                await RunAndReport("-Action Uninstall " + Common());
                return;
            }

            if (last == null)
            {
                var none = MessageBox.Show(this,
                    "No install backup was found. Remove only the mod files this installer adds? UE4SS stays in place.",
                    "Uninstall", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (none != DialogResult.Yes) return;
                await RemoveAllListedAsync();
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
                Log("Removing the mod files only...");
                await RemoveAllListedAsync();
            }
        }

        // "Standalone", "UPlus" or "RemoveAll" for the newest backup that has not been restored yet, or null.
        static string LastInstallEdition()
        {
            string backups = Path.Combine(Program.DataDir, "backups");
            if (!Directory.Exists(backups)) return null;
            string best = null;
            foreach (var dir in Directory.GetDirectories(backups))
            {
                string name = Path.GetFileName(dir);
                if (name.EndsWith("_Standalone", StringComparison.Ordinal) || name.EndsWith("_UPlus", StringComparison.Ordinal)
                    || name.EndsWith("_RemoveAll", StringComparison.Ordinal))
                {
                    if (best == null || string.CompareOrdinal(name, best) > 0) best = name;
                }
            }
            if (best == null) return null;
            if (best.EndsWith("_RemoveAll", StringComparison.Ordinal)) return "RemoveAll";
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
                if (manifest == null)
                {
                    Log("The mod list is not loaded, so the UE4SS settings file is unavailable. Nothing was installed.");
                    return;
                }
                // The update replaces the UE4SS core and settings only. Mods already in the game are left alone.
                string stage = await PayloadSource.StageAsync(manifest, new List<string>(), true, Log);
                Log("Installing " + rel.Tag + " (UE4SS core only)...");
                await RunAndReportAfterUpdate(zipPath, hash, stage);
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

        async Task RunAndReportAfterUpdate(string zipPath, string hash, string stage)
        {
            try
            {
                int code = await RunInstallerAsync("-Edition Standalone -Action Install " + Common()
                    + " -CoreOnly -PayloadDir \"" + stage + "\""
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
