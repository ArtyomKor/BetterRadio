using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;

namespace BetterRadioAddonWizard
{
    internal sealed class ConfigResult
    {
        public string ModName;
        public string ModAuthor;
        public string ModVersion;
        public string SupportedGame;
        public string ManagedPath;
        public string BetterRadioDll;
        public string MscModsPath;
        public string MwcModsPath;
        public string ExtraReferences;
        public string ModSettingsRegistration;
        public string ModSettingsMethod;
        public string StationApi;
    }

    internal sealed class ConfigForm : Form
    {
        private readonly TextBox _txtMscFolder = new TextBox();
        private readonly TextBox _txtMwcFolder = new TextBox();
        private readonly TextBox _txtBetterRadio = new TextBox();
        private readonly TextBox _txtModName = new TextBox();
        private readonly TextBox _txtAuthor = new TextBox();
        private readonly TextBox _txtVersion = new TextBox();
        private readonly ComboBox _cboTarget = new ComboBox();
        private readonly ComboBox _cboStationApi = new ComboBox();
        private readonly CheckBox _chkModSettings = new CheckBox();
        private readonly CheckBox _chkOnLoad = new CheckBox();
        private readonly CheckBox _chkPlayMaker = new CheckBox();
        private readonly CheckBox _chkAssemblyCSharp = new CheckBox();
        private readonly CheckBox _chkCInput = new CheckBox();
        private readonly CheckBox _chkUnityUi = new CheckBox();
        private readonly CheckBox _chkHarmony = new CheckBox();
        private readonly CheckBox _chkFirstpass = new CheckBox();
        private bool _betterRadioAuto = true;
        private bool _updating;

        public ConfigResult Result { get; private set; }

        public ConfigForm(string defaultProjectName)
        {
            Text = "Configure BetterRadio Addon";
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ClientSize = new Size(620, 785);
            Font = new Font("Segoe UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
            BackColor = Color.White;

            var title = new Label
            {
                Text = "BetterRadio Addon Template Config",
                Font = new Font("Segoe UI", 16F, FontStyle.Regular, GraphicsUnit.Point),
                AutoSize = true,
                Location = new Point(18, 14)
            };
            Controls.Add(title);

            int y = 62;
            AddFolderRow("My Summer Car folder:", _txtMscFolder, ref y);
            AddFolderRow("My Winter Car folder:", _txtMwcFolder, ref y);
            AddFileRow("BetterRadio.dll:", _txtBetterRadio, ref y);

            // Name / Author / Version row
            var lblName = new Label { Text = "Name of your mod:", Location = new Point(18, y), AutoSize = true };
            var lblAuthor = new Label { Text = "Author:", Location = new Point(260, y), AutoSize = true };
            var lblVersion = new Label { Text = "Version:", Location = new Point(492, y), AutoSize = true };
            Controls.Add(lblName);
            Controls.Add(lblAuthor);
            Controls.Add(lblVersion);
            y += 22;
            _txtModName.Location = new Point(18, y);
            _txtModName.Size = new Size(230, 23);
            _txtModName.Text = defaultProjectName;
            _txtAuthor.Location = new Point(260, y);
            _txtAuthor.Size = new Size(220, 23);
            _txtAuthor.Text = "Your Name";
            _txtVersion.Location = new Point(492, y);
            _txtVersion.Size = new Size(108, 23);
            _txtVersion.Text = "1.0.0";
            Controls.Add(_txtModName);
            Controls.Add(_txtAuthor);
            Controls.Add(_txtVersion);
            y += 38;

            // Left: Setup for me
            var grpSetup = new GroupBox
            {
                Text = "Setup for me",
                Location = new Point(18, y),
                Size = new Size(280, 255)
            };
            _chkOnLoad.Text = "Setup OnLoad";
            _chkOnLoad.Location = new Point(16, 28);
            _chkOnLoad.AutoSize = true;
            _chkOnLoad.Checked = true;
            _chkOnLoad.Enabled = false;
            grpSetup.Controls.Add(_chkOnLoad);

            _chkModSettings.Text = "Setup ModSettings";
            _chkModSettings.Location = new Point(16, 56);
            _chkModSettings.AutoSize = true;
            _chkModSettings.Checked = true;
            grpSetup.Controls.Add(_chkModSettings);

            var lblSetupNote = new Label
            {
                Text = "OnLoad registers your station/module\r\nvia BetterRadioApi. ModSettings adds\r\na settings hook for your mod.",
                Location = new Point(16, 96),
                Size = new Size(250, 70),
                ForeColor = SystemColors.GrayText
            };
            grpSetup.Controls.Add(lblSetupNote);
            Controls.Add(grpSetup);

            // Right: additional references
            var grpRefs = new GroupBox
            {
                Text = "Add additional references",
                Location = new Point(318, y),
                Size = new Size(282, 255)
            };
            _chkPlayMaker.Text = "PlayMaker.dll";
            _chkAssemblyCSharp.Text = "Assembly-CSharp.dll";
            _chkCInput.Text = "cInput.dll";
            _chkUnityUi.Text = "UnityEngine.UI.dll";
            _chkHarmony.Text = "0Harmony.dll";
            _chkFirstpass.Text = "Assembly-CSharp-firstpass.dll";
            CheckBox[] refs = { _chkPlayMaker, _chkAssemblyCSharp, _chkCInput, _chkUnityUi, _chkHarmony, _chkFirstpass };
            for (int i = 0; i < refs.Length; i++)
            {
                refs[i].Location = new Point(16, 28 + i * 32);
                refs[i].AutoSize = true;
                grpRefs.Controls.Add(refs[i]);
            }
            Controls.Add(grpRefs);

            y += 270;
            var grpAdvanced = new GroupBox
            {
                Text = "Advanced",
                Location = new Point(18, y),
                Size = new Size(582, 115)
            };
            var lblTarget = new Label { Text = "Target:", Location = new Point(14, 31), AutoSize = true };
            _cboTarget.Location = new Point(105, 27);
            _cboTarget.Size = new Size(300, 23);
            _cboTarget.DropDownStyle = ComboBoxStyle.DropDownList;
            _cboTarget.Items.AddRange(new object[]
            {
                "Both (MSC + MWC)",
                "My Winter Car",
                "My Summer Car"
            });
            _cboTarget.SelectedIndex = 0;
            grpAdvanced.Controls.Add(lblTarget);
            grpAdvanced.Controls.Add(_cboTarget);

            var lblStationApi = new Label { Text = "Station API:", Location = new Point(14, 70), AutoSize = true };
            _cboStationApi.Location = new Point(105, 66);
            _cboStationApi.Size = new Size(300, 23);
            _cboStationApi.DropDownStyle = ComboBoxStyle.DropDownList;
            _cboStationApi.Items.AddRange(new object[]
            {
                "TrackListStation (new, recommended)",
                "RadioStation (old, full control)"
            });
            _cboStationApi.SelectedIndex = 0;
            grpAdvanced.Controls.Add(lblStationApi);
            grpAdvanced.Controls.Add(_cboStationApi);
            Controls.Add(grpAdvanced);
            y += 130;

            var lblHint = new Label
            {
                Text = "* You can change all of this later in the generated .csproj file.",
                Location = new Point(18, y),
                AutoSize = true,
                ForeColor = SystemColors.GrayText
            };
            Controls.Add(lblHint);

            var btnOk = new Button
            {
                Text = "Done",
                Location = new Point(ClientSize.Width - 100, ClientSize.Height - 44),
                Size = new Size(82, 30)
            };
            btnOk.Click += OnDone;
            Controls.Add(btnOk);
            AcceptButton = btnOk;

            // Defaults
            AutoDetectFolders();
            _txtBetterRadio.TextChanged += (s, e) =>
            {
                if (!_updating) _betterRadioAuto = false;
            };
            _txtMscFolder.TextChanged += (s, e) => UpdateBetterRadioPath();
            _txtMwcFolder.TextChanged += (s, e) => UpdateBetterRadioPath();
            _cboTarget.SelectedIndexChanged += (s, e) => UpdateBetterRadioPath();
            UpdateBetterRadioPath();
        }

        private void AddFolderRow(string label, TextBox box, ref int y)
        {
            var lbl = new Label { Text = label, Location = new Point(18, y), AutoSize = true };
            Controls.Add(lbl);
            y += 20;
            box.Location = new Point(18, y);
            box.Size = new Size(485, 23);
            Controls.Add(box);
            var btn = new Button { Text = "Browse...", Location = new Point(508, y - 2), Size = new Size(92, 27) };
            btn.Click += (s, e) =>
            {
                using (var dlg = new FolderBrowserDialog())
                {
                    dlg.SelectedPath = box.Text;
                    if (dlg.ShowDialog(this) == DialogResult.OK)
                    {
                        box.Text = dlg.SelectedPath;
                        UpdateBetterRadioPath();
                    }
                }
            };
            Controls.Add(btn);
            y += 38;
        }

        private void AddFileRow(string label, TextBox box, ref int y)
        {
            var lbl = new Label { Text = label, Location = new Point(18, y), AutoSize = true };
            Controls.Add(lbl);
            y += 20;
            box.Location = new Point(18, y);
            box.Size = new Size(485, 23);
            Controls.Add(box);
            var btn = new Button { Text = "Browse...", Location = new Point(508, y - 2), Size = new Size(92, 27) };
            btn.Click += (s, e) =>
            {
                using (var dlg = new OpenFileDialog())
                {
                    dlg.Filter = "BetterRadio.dll|BetterRadio.dll|DLL files (*.dll)|*.dll|All files (*.*)|*.*";
                    dlg.CheckFileExists = true;
                    if (File.Exists(box.Text)) dlg.FileName = box.Text;
                    if (dlg.ShowDialog(this) == DialogResult.OK)
                    {
                        box.Text = dlg.FileName;
                        _betterRadioAuto = false;
                    }
                }
            };
            Controls.Add(btn);
            y += 38;
        }

        private void AutoDetectFolders()
        {
            string steamRoot = FindSteamRoot();
            if (!string.IsNullOrEmpty(steamRoot))
            {
                string msc = FindGameFolder(steamRoot, "My Summer Car");
                string mwc = FindGameFolder(steamRoot, "My Winter Car");
                if (!string.IsNullOrEmpty(msc)) _txtMscFolder.Text = msc;
                if (!string.IsNullOrEmpty(mwc)) _txtMwcFolder.Text = mwc;
            }
        }

        private static string FindSteamRoot()
        {
            try
            {
                object value = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null);
                string path = value as string;
                if (!string.IsNullOrEmpty(path) && Directory.Exists(path))
                    return path.Replace('/', '\\');
            }
            catch { }
            try
            {
                object value = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null);
                string path = value as string;
                if (!string.IsNullOrEmpty(path) && Directory.Exists(path))
                    return path.Replace('/', '\\');
            }
            catch { }
            return "";
        }

        private static string FindGameFolder(string steamRoot, string gameName)
        {
            var roots = new List<string> { steamRoot };
            try
            {
                string vdf = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
                if (File.Exists(vdf))
                {
                    string text = File.ReadAllText(vdf);
                    foreach (Match match in Regex.Matches(text, "\"path\"\\s+\"([^\"]+)\""))
                    {
                        string lib = match.Groups[1].Value.Replace("\\\\", "\\");
                        if (Directory.Exists(lib) && !roots.Contains(lib)) roots.Add(lib);
                    }
                }
            }
            catch { }
            foreach (string root in roots)
            {
                string candidate = Path.Combine(root, "steamapps", "common", gameName);
                if (Directory.Exists(candidate)) return candidate;
            }
            return "";
        }

        private string GetTargetGame()
        {
            if (_cboTarget.SelectedIndex == 1) return "My Winter Car";
            if (_cboTarget.SelectedIndex == 2) return "My Summer Car";
            return "Both";
        }

        private string GetManagedPath()
        {
            string target = GetTargetGame();
            string mscRoot = NormalizeGameRoot(_txtMscFolder.Text);
            string mwcRoot = NormalizeGameRoot(_txtMwcFolder.Text);
            if (target == "My Winter Car")
                return string.IsNullOrEmpty(mwcRoot) ? "" : ManagedDir(mwcRoot, true);
            if (target == "My Summer Car")
                return string.IsNullOrEmpty(mscRoot) ? "" : ManagedDir(mscRoot, false);
            // Both: prefer My Winter Car, fall back to My Summer Car.
            if (!string.IsNullOrEmpty(mwcRoot) && Directory.Exists(ManagedDir(mwcRoot, true)))
                return ManagedDir(mwcRoot, true);
            if (!string.IsNullOrEmpty(mscRoot))
                return ManagedDir(mscRoot, false);
            if (!string.IsNullOrEmpty(mwcRoot))
                return ManagedDir(mwcRoot, true);
            return "";
        }

        private void UpdateBetterRadioPath()
        {
            if (!_betterRadioAuto) return;
            _updating = true;
            try
            {
                string target = GetTargetGame();
                string mscRoot = NormalizeGameRoot(_txtMscFolder.Text);
                string mwcRoot = NormalizeGameRoot(_txtMwcFolder.Text);
                string root = target == "My Summer Car" ? mscRoot :
                    (target == "My Winter Car" ? mwcRoot : (!string.IsNullOrEmpty(mwcRoot) ? mwcRoot : mscRoot));
                _txtBetterRadio.Text = string.IsNullOrEmpty(root)
                    ? ""
                    : Path.Combine(root, "Mods", "BetterRadio.dll");
            }
            finally
            {
                _updating = false;
            }
        }

        private static string NormalizeGameRoot(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            string p = path.Trim().Trim('"').TrimEnd('\\', '/');
            string lower = p.ToLowerInvariant();
            string[] managedSuffixes =
            {
                "\\mywintercar_data\\managed",
                "\\mysummercar_data\\managed"
            };
            foreach (string suffix in managedSuffixes)
            {
                if (lower.EndsWith(suffix))
                    return p.Substring(0, p.Length - suffix.Length);
            }
            if (lower.EndsWith("\\mywintercar_data") || lower.EndsWith("\\mysummercar_data"))
                return Path.GetDirectoryName(p) ?? p;
            return p;
        }

        private static string ManagedDir(string root, bool winter)
        {
            return Path.Combine(root, winter ? "mywintercar_Data" : "mysummercar_Data", "Managed");
        }

        private static string ModsDir(string root)
        {
            return string.IsNullOrEmpty(root) ? "NONE" : Path.Combine(root, "Mods");
        }

        private void OnDone(object sender, EventArgs e)
        {
            string name = _txtModName.Text.Trim();
            if (name.Length == 0)
            {
                MessageBox.Show(this, "Enter the mod name.", "BetterRadio Addon", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string author = _txtAuthor.Text.Trim();
            if (author.Length == 0) author = "Unknown";
            string version = _txtVersion.Text.Trim();
            if (version.Length == 0) version = "1.0.0";

            string target = GetTargetGame();
            string managedPath = GetManagedPath();
            if (string.IsNullOrEmpty(managedPath))
            {
                MessageBox.Show(this, "Select the game folder for the target game.", "BetterRadio Addon", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (!Directory.Exists(managedPath))
            {
                var answer = MessageBox.Show(
                    this,
                    "Managed folder was not found:\r\n" + managedPath + "\r\n\r\nContinue anyway?",
                    "BetterRadio Addon",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning);
                if (answer != DialogResult.Yes) return;
            }

            string betterRadio = _txtBetterRadio.Text.Trim().Trim('"');
            if (string.IsNullOrEmpty(betterRadio))
            {
                MessageBox.Show(this, "Select the BetterRadio.dll path.", "BetterRadio Addon", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (!File.Exists(betterRadio))
            {
                var answer = MessageBox.Show(
                    this,
                    "BetterRadio.dll was not found:\r\n" + betterRadio + "\r\n\r\nContinue anyway?",
                    "BetterRadio Addon",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning);
                if (answer != DialogResult.Yes) return;
            }

            string mscRoot = NormalizeGameRoot(_txtMscFolder.Text);
            string mwcRoot = NormalizeGameRoot(_txtMwcFolder.Text);

            string supportedGame = target == "My Winter Car"
                ? "Game.MyWinterCar"
                : (target == "My Summer Car" ? "Game.MySummerCar" : "Game.MySummerCar_And_MyWinterCar");

            Result = new ConfigResult
            {
                ModName = name,
                ModAuthor = author,
                ModVersion = version,
                SupportedGame = supportedGame,
                ManagedPath = XmlEscape(managedPath),
                BetterRadioDll = XmlEscape(betterRadio),
                MscModsPath = XmlEscape(ModsDir(mscRoot)),
                MwcModsPath = XmlEscape(ModsDir(mwcRoot)),
                ExtraReferences = BuildExtraReferences(managedPath),
                ModSettingsRegistration = _chkModSettings.Checked
                    ? "            SetupFunction(Setup.ModSettings, Mod_Settings);\r\n"
                    : "",
                ModSettingsMethod = _chkModSettings.Checked
                    ? "        private void Mod_Settings()\r\n        {\r\n            // Add your mod settings here.\r\n        }\r\n\r\n"
                    : "",
                StationApi = _cboStationApi.SelectedIndex == 1 ? "radio" : "tracklist"
            };
            DialogResult = DialogResult.OK;
            Close();
        }

        private string BuildExtraReferences(string managedPath)
        {
            var sb = new StringBuilder();
            if (_chkAssemblyCSharp.Checked) AppendRef(sb, managedPath, "Assembly-CSharp");
            if (_chkFirstpass.Checked) AppendRef(sb, managedPath, "Assembly-CSharp-firstpass");
            if (_chkPlayMaker.Checked) AppendRef(sb, managedPath, "PlayMaker");
            if (_chkUnityUi.Checked) AppendRef(sb, managedPath, "UnityEngine.UI");
            if (_chkHarmony.Checked) AppendRef(sb, managedPath, "0Harmony");
            if (_chkCInput.Checked) AppendRef(sb, managedPath, "cInput");
            return sb.ToString();
        }

        private static void AppendRef(StringBuilder sb, string managedPath, string name)
        {
            sb.Append("    <Reference Include=\"").Append(name).Append("\">\r\n");
            sb.Append("      <HintPath>").Append(XmlEscape(managedPath)).Append("\\").Append(name).Append(".dll</HintPath>\r\n");
            sb.Append("      <Private>False</Private>\r\n");
            sb.Append("    </Reference>\r\n");
        }

        private static string XmlEscape(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            return value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        }
    }
}
