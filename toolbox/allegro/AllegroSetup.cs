using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace XiaokaiSetup
{
    static class AllegroSkills
    {
        public static IEnumerable<string> Names
        {
            get
            {
                yield return "allegro.install.ps1";
                foreach (string file in XiaokaiAllegro.SkillFiles.Names) yield return "allegro." + file;
            }
        }

        public static long TotalBytes()
        {
            long total = 0;
            foreach (string name in Names) total += Payload.Size(name);
            return total;
        }

        // Use the same byte-preserving, backup/rollback installer as standalone deployment.
        static string RunTarget(string home, bool uninstall)
        {
            string stage = Path.Combine(Path.GetTempPath(), "xk-allegro-stage-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(stage, "skill"));
            try
            {
                string script = Path.Combine(stage, "install.ps1");
                Payload.Extract("allegro.install.ps1", script, null);
                if (!uninstall)
                    foreach (string name in XiaokaiAllegro.SkillFiles.Names)
                        Payload.Extract("allegro." + name, Path.Combine(stage, "skill", name), null);
                var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(
                    Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe"));
                // UTF-16 encoded commands preserve Chinese TEMP/HOME and apostrophes.
                // Catch script errors here so the UI receives one useful message,
                // without PowerShell stack traces or temporary script line numbers.
                string command = "$ErrorActionPreference='Stop'; "
                    + "[Console]::OutputEncoding=New-Object Text.UTF8Encoding($false); try { & '"
                    + script.Replace("'", "''") + "' -HomeDirectory '" + home.Replace("'", "''")
                    + "'" + (uninstall ? " -Uninstall" : "")
                    + " } catch { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }";
                start.Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -OutputFormat Text -EncodedCommand "
                    + Convert.ToBase64String(Encoding.Unicode.GetBytes(command));
                start.StandardOutputEncoding = Encoding.UTF8;
                start.StandardErrorEncoding = Encoding.UTF8;
                start.UseShellExecute = false;
                start.CreateNoWindow = true;
                start.RedirectStandardOutput = true;
                start.RedirectStandardError = true;
                using (Process process = Process.Start(start))
                {
                    // Drain both redirected streams concurrently: PowerShell can
                    // otherwise fill stderr while the parent waits on stdout.
                    var error = new StringBuilder();
                    process.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e)
                    {
                        if (e.Data != null) error.AppendLine(e.Data);
                    };
                    process.BeginErrorReadLine();
                    string output = process.StandardOutput.ReadToEnd();
                    process.WaitForExit();
                    if (process.ExitCode != 0) throw new IOException("Allegro SKILL 安装失败：" + output + error);
                    return output;
                }
            }
            finally
            {
                // The absolute target is the fresh directory created above, under TEMP.
                if (Path.GetDirectoryName(stage).Equals(Path.GetTempPath().TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
                    && Path.GetFileName(stage).StartsWith("xk-allegro-stage-", StringComparison.Ordinal))
                    Directory.Delete(stage, true);
            }
        }

        public static bool Apply(IReport report, bool uninstall)
        {
            try
            {
                List<string> homes = XiaokaiAllegro.SkillFiles.FindHomes(null);
                if (homes.Count == 0)
                {
                    report.Note("未找到 Allegro 用户目录，跳过 SKILL 安装；安装 Allegro 后重新运行本安装包即可。");
                    return true;
                }
                foreach (string home in homes)
                {
                    if (uninstall && !File.Exists(Path.Combine(home, "pcbenv", "allegro.ilinit"))) continue;
                    report.Step((uninstall ? "移除" : "安装") + " Allegro SKILL：" + home);
                    report.Note(RunTarget(home, uninstall).Trim());
                }
                report.Note(uninstall ? "已移除 Allegro 自动加载入口，脚本及备份保留。请重启 Allegro。"
                    : "Allegro SKILL 已默认安装；重启 Allegro 后按 Alt+K 使用。");
                return true;
            }
            catch (Exception ex) { report.Fail(ex.Message); return false; }
        }

        static string PathAlias(string pcb)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                    "XiaokaiAllegro-" + BitConverter.ToString(sha.ComputeHash(
                        Encoding.UTF8.GetBytes(Path.GetFullPath(pcb).TrimEnd('\\', '/').ToUpperInvariant())))
                        .Replace("-", "").ToLowerInvariant());
        }

        sealed class HomeTestReport : IReport
        {
            public int Targets;
            public string Error;
            public void Step(string text) { Targets++; }
            public void Fail(string text) { Error = text; }
            public void Ok(string text) { }
            public void Warn(string text) { }
            public void Note(string text) { }
            public void Bytes(long count) { }
            public void Phase(string text) { }
        }

        public static string TestHomeSelection()
        {
            string root = Path.Combine(Path.GetTempPath(), "xk-allegro-homes-" + Guid.NewGuid().ToString("N"));
            string home = Path.Combine(root, "Cadence", "SPB_Data");
            string profile = Path.Combine(root, "Users", "喜乐");
            string other = Path.Combine(root, "Other", "SPB_Data");
            Directory.CreateDirectory(home);
            Directory.CreateDirectory(Path.Combine(profile, "pcbenv"));
            Directory.CreateDirectory(other);
            try
            {
                var selected = XiaokaiAllegro.SkillFiles.SelectHomes(home, profile, new[] { other, home });
                if (selected.Count != 1 || selected[0] != home) return "HOME did not suppress USERPROFILE and scan targets";
                selected = XiaokaiAllegro.SkillFiles.SelectHomes(home + "\\pcbenv\\", profile, new[] { other });
                if (selected.Count != 1 || selected[0] != home) return "pcbenv/trailing separator normalization failed";
                selected = XiaokaiAllegro.SkillFiles.SelectHomes(profile, null, new[] { home });
                if (selected.Count != 1 || selected[0] != profile) return "Chinese HOME was not honored";
                selected = XiaokaiAllegro.SkillFiles.SelectHomes(Path.Combine(root, "missing"), profile, new[] { home });
                if (selected.Count != 1 || selected[0] != profile) return "USERPROFILE fallback failed";
                selected = XiaokaiAllegro.SkillFiles.SelectHomes(null, root, new[] { home, other });
                if (selected.Count != 1 || selected[0] != home) return "scan fallback installed more than once";
                selected = XiaokaiAllegro.SkillFiles.SelectHomes(null, root, new string[0]);
                if (selected.Count != 0) return "plain Windows profile mistaken for Cadence HOME";
                string oldHome = Environment.GetEnvironmentVariable("HOME");
                string oldProfile = Environment.GetEnvironmentVariable("USERPROFILE");
                try
                {
                    Environment.SetEnvironmentVariable("HOME", home);
                    Environment.SetEnvironmentVariable("USERPROFILE", profile);
                    var report = new HomeTestReport();
                    if (!Apply(report, false) || report.Targets != 1) return report.Error ?? "installer ran more than once";
                    if (!XiaokaiAllegro.SkillFiles.Enabled(Path.Combine(home, "pcbenv"), XiaokaiAllegro.SkillFiles.Names))
                        return "selected HOME not actually installed";
                    if (Directory.GetFileSystemEntries(Path.Combine(profile, "pcbenv")).Length != 0)
                        return "unused Chinese profile was modified";
                    report = new HomeTestReport();
                    if (!Apply(report, true) || report.Targets != 1) return report.Error ?? "uninstall target mismatch";
                }
                finally
                {
                    Environment.SetEnvironmentVariable("HOME", oldHome);
                    Environment.SetEnvironmentVariable("USERPROFILE", oldProfile);
                }
                return null;
            }
            catch (Exception ex) { return ex.ToString(); }
            finally
            {
                string alias = PathAlias(Path.Combine(home, "pcbenv"));
                if (Directory.Exists(alias)) Directory.Delete(alias);
                Directory.Delete(root, true);
            }
        }

        public static string TestLifecycle() { return TestLifecycle(false); }

        public static string TestLifecycle(bool unicode)
        {
            string home = Path.Combine(Path.GetTempPath(), "xk-allegro-lifecycle-" + Guid.NewGuid().ToString("N")
                + (unicode ? "-中文用户's" : ""));
            string pcb = Path.Combine(home, "pcbenv");
            Directory.CreateDirectory(pcb);
            byte[] original = Encoding.GetEncoding(936).GetBytes("; 原有中文配置\r\nprintln(\"user init\")\r\n");
            string init = Path.Combine(pcb, "allegro.ilinit");
            try
            {
                File.WriteAllBytes(init, original);
                File.WriteAllText(Path.Combine(pcb, "Quick_ColorS.il"), "; existing user script");
                RunTarget(home, false);
                byte[] installed = File.ReadAllBytes(init);
                for (int i = 0; i < original.Length; i++)
                    if (installed[i] != original[i]) return "installation changed original bytes";
                for (int i = original.Length; i < installed.Length; i++)
                    if (installed[i] > 127) return "non-ASCII managed startup block";
                if (unicode)
                {
                    string alias = PathAlias(pcb);
                    if (!Directory.Exists(alias)) return "Chinese HOME alias missing";
                    foreach (string file in XiaokaiAllegro.SkillFiles.Names)
                        if (!File.Exists(Path.Combine(alias, file))) return "alias cannot reach " + file;
                }
                foreach (string file in XiaokaiAllegro.SkillFiles.Names)
                    if (!File.Exists(Path.Combine(pcb, file))) return "missing installed " + file;
                if (!XiaokaiAllegro.SkillFiles.Enabled(pcb, XiaokaiAllegro.SkillFiles.Names)) return "startup missing";
                string first = Convert.ToBase64String(File.ReadAllBytes(init));
                RunTarget(home, false);
                if (first != Convert.ToBase64String(File.ReadAllBytes(init))) return "upgrade duplicates or changes startup";
                if (Directory.GetFiles(Path.Combine(pcb, "xiaokai-allegro-backup"), "Quick_ColorS.il", SearchOption.AllDirectories).Length < 1)
                    return "original script not backed up";
                RunTarget(home, true);
                if (Convert.ToBase64String(original) != Convert.ToBase64String(File.ReadAllBytes(init)))
                    return "uninstall changed original bytes";
                if (!File.Exists(Path.Combine(pcb, "Quick_ColorS.il"))) return "uninstall deleted script";
                File.WriteAllText(init, "; BEGIN XIAOKAI ALLEGRO SELECTED TOOLS");
                try { RunTarget(home, false); return "malformed block accepted"; }
                catch (IOException ex)
                {
                    if (!ex.Message.Contains("Ambiguous Xiaokai startup block")) return "actionable error missing";
                    if (ex.Message.Contains("CategoryInfo") || ex.Message.Contains("install.ps1:"))
                        return "PowerShell error trace leaked into installer UI";
                }
                return null;
            }
            catch (Exception ex) { return ex.ToString(); }
            finally
            {
                if (Path.GetDirectoryName(home).Equals(Path.GetTempPath().TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
                    && Path.GetFileName(home).StartsWith("xk-allegro-lifecycle-", StringComparison.Ordinal))
                {
                    string alias = PathAlias(pcb);
                    if (Directory.Exists(alias)) Directory.Delete(alias);
                    Directory.Delete(home, true);
                }
            }
        }
    }
}
