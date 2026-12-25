using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace AndroidTool
{
    /// <summary>
    /// 选择在线设备安装 APK，在覆盖冲突时读取版本与签名进行比对。
    /// </summary>
    internal static class Installer
    {
        private const string CompatibilityOption = "--bypass-low-target-sdk-block";

        internal static Dictionary<string, string> Devices(CancellationToken token, out string tip)
        {
            string output = Toolbox.Run("adb", token, "devices", "-l");
            var devices = new Dictionary<string, string>(StringComparer.Ordinal);
            var notes = new List<string>();
            foreach (Match row in Regex.Matches(output, @"(?m)^(\S+)[ \t]+(device|unauthorized|offline)\b[^\r\n]*"))
            {
                string serial = row.Groups[1].Value;
                switch (row.Groups[2].Value)
                {
                    case "unauthorized":
                        notes.Add(serial + " 未授权，请在设备上允许 USB 调试。");
                        break;
                    case "offline":
                        notes.Add(serial + " 离线，请检查连接。");
                        break;
                    default:
                        string model = Regex.Match(row.Value, @"\bmodel:(\S+)").Groups[1].Value;
                        devices[serial] = (model.Length == 0 ? "Android 设备" : model.Replace('_', ' ')) + "  ·  " + serial;
                        break;
                }
            }
            tip = string.Join(" ", notes);
            return devices;
        }

        internal static string Install(string serial, string apk, bool legacy, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(serial)) throw new InvalidOperationException("请先选择目标设备。");
            if (!File.Exists(apk) || !string.Equals(Path.GetExtension(apk), ".apk", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请选择一个存在的 APK 文件。");

            apk = Path.GetFullPath(apk);
            using (File.Open(apk, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                string tip;
                if (!Devices(token, out tip).ContainsKey(serial))
                    throw new InvalidOperationException("所选设备 " + serial + " 已断开或未授权，未执行安装。" + tip);

                string output;
                bool success = TryInstall(serial, apk, legacy ? "-t" : CompatibilityOption, token, out output);
                string note = "";
                // 只有明确拒绝此选项的旧系统才重试，其他失败均保留原始结果。
                if (!success && !legacy && Regex.IsMatch(output,
                    @"(?i)\b(?:unknown|unrecognized|unsupported)\s+(?:option|argument|flag)[: \t]+['""]?" +
                    CompatibilityOption + @"(?:['""]|\s|$)"))
                {
                    note = "设备不支持 " + CompatibilityOption + "，已改用 install -r。\n";
                    success = TryInstall(serial, apk, null, token, out output);
                }
                if (success) return note + "安装成功，目标设备 " + serial + "。\n\n" + output;

                string code = Regex.Match(output, @"\bINSTALL_(?:FAILED|PARSE_FAILED)_[A-Z0-9_]+\b").Value;
                var report = new StringBuilder(note).AppendLine(Reason(code)).AppendLine("设备    " + serial);
                if (code == "INSTALL_FAILED_UPDATE_INCOMPATIBLE" || code == "INSTALL_FAILED_VERSION_DOWNGRADE" ||
                    code == "INSTALL_FAILED_ALREADY_EXISTS" || code == "INSTALL_FAILED_DUPLICATE_PACKAGE")
                    Compare(report, serial, apk, token);
                throw new InvalidOperationException(report.AppendLine().AppendLine("ADB 返回").Append(output).ToString());
            }
        }

        private static bool TryInstall(string serial, string apk, string option, CancellationToken token, out string output)
        {
            var args = new List<string> { "-s", serial, "install", "-r" };
            if (option != null) args.Add(option);
            args.Add(apk);
            try
            {
                output = Toolbox.Run("adb", token, args.ToArray()).Trim();
                return Regex.IsMatch(output, @"(?m)^Success\s*$") && !output.Contains("Failure [");
            }
            catch (InvalidOperationException ex)
            {
                output = ex.Message;
                return false;
            }
        }

        private static string Reason(string code)
        {
            switch (code)
            {
                case "INSTALL_FAILED_VERSION_DOWNGRADE": return "待安装版本过低，设备拒绝降级。";
                case "INSTALL_FAILED_UPDATE_INCOMPATIBLE": return "签名冲突或同名应用无法兼容升级。";
                case "INSTALL_FAILED_ALREADY_EXISTS":
                case "INSTALL_FAILED_DUPLICATE_PACKAGE": return "设备已存在同名应用。";
                case "INSTALL_FAILED_CONFLICTING_PROVIDER": return "内容提供者的标识已被其他应用占用。";
                case "INSTALL_FAILED_DUPLICATE_PERMISSION": return "其他应用已声明相同权限。";
                case "INSTALL_FAILED_SHARED_USER_INCOMPATIBLE": return "共享用户或签名不兼容。";
                case "INSTALL_FAILED_UID_CHANGED":
                case "INSTALL_FAILED_PACKAGE_CHANGED": return "应用标识或 UID 已变化。";
                case "INSTALL_FAILED_PERMISSION_MODEL_DOWNGRADE": return "设备拒绝降低权限模型。";
                case "INSTALL_FAILED_INSUFFICIENT_STORAGE": return "设备存储空间不足。";
                case "INSTALL_FAILED_USER_RESTRICTED":
                case "INSTALL_FAILED_ABORTED": return "安装被取消或受到设备策略限制。";
                case "INSTALL_FAILED_NO_MATCHING_ABIS": return "安装包不支持该设备的 CPU 架构。";
                case "INSTALL_FAILED_OLDER_SDK": return "设备系统版本低于应用要求。";
                case "INSTALL_FAILED_TEST_ONLY": return "该 APK 仅供测试，请使用带 -t 的安装方式。";
                case "INSTALL_FAILED_INVALID_APK":
                case "INSTALL_FAILED_MISSING_SPLIT": return "安装包无效或缺少分包。";
                case "INSTALL_PARSE_FAILED_NO_CERTIFICATES": return "无法验证待安装包的签名。";
                default: return "未能确认安装成功，请查看 ADB 返回信息。";
            }
        }

        private static string Fingerprints(string apk, CancellationToken token)
        {
            string certificates = ApkAnalysis.Verify(apk, token);
            var digests = Regex.Matches(certificates, @"(?i)certificate SHA-256 digest:\s*([a-f0-9]{64})\b")
                .Cast<Match>().Select(m => m.Groups[1].Value.ToUpperInvariant()).Distinct().OrderBy(s => s);
            string result = string.Join("、", digests);
            if (result.Length == 0) throw new InvalidDataException("未找到签名证书指纹。");
            return result;
        }

        private static void Compare(StringBuilder report, string serial, string apk, CancellationToken token)
        {
            try
            {
                string info = Toolbox.Run("aapt2", token, "dump", "badging", apk);
                string header = ApkAnalysis.Field(info, @"^package: (.+)");
                string package = ApkAnalysis.Field(header, @"^name='([^']+)'");
                // 传给设备 shell 的包名和用户编号只允许规定的字符。
                if (!Regex.IsMatch(package, @"\A[A-Za-z][A-Za-z0-9_]*(?:\.[A-Za-z][A-Za-z0-9_]*)+\z"))
                    throw new InvalidDataException("无法确定应用包名。");
                report.AppendLine("包名    " + package);
                report.AppendLine("待安装    " + ApkAnalysis.Field(header, @"\bversionName='([^']+)'") +
                    "  (versionCode " + ApkAnalysis.Field(header, @"\bversionCode='(\d+)'") + ")");
                string user = Toolbox.Run("adb", token, "-s", serial, "shell", "am", "get-current-user").Trim();
                if (!Regex.IsMatch(user, @"\A[0-9]+\z")) throw new InvalidDataException("无法确定设备当前用户。");
                string paths = Toolbox.Run("adb", token, "-s", serial, "shell", "pm", "path", "--user", user, package);
                var files = Regex.Matches(paths, @"(?m)^package:(/[^\r\n]+\.apk)\r?$").Cast<Match>()
                    .Select(m => m.Groups[1].Value).ToArray();
                string path = files.FirstOrDefault(s => s.EndsWith("/base.apk")) ?? files.FirstOrDefault();
                if (path == null) throw new InvalidDataException("当前用户未找到同名应用的安装路径。");
                string installed = Toolbox.Run("adb", token, "-s", serial, "shell", "dumpsys", "package", package);
                report.AppendLine("已安装    " + ApkAnalysis.Field(installed, @"^[ \t]*versionName=([^\r\n]+)") +
                    "  (versionCode " + ApkAnalysis.Field(installed, @"^[ \t]*versionCode=(\d+)") + ")");

                // 用同一工具验证两份 APK，避免将 dumpsys 的短摘要误作证书指纹。
                string incoming = Fingerprints(apk, token);
                report.AppendLine("待安装证书 SHA-256    " + incoming);
                string temp = Path.Combine(Path.GetTempPath(), "AndroidTool-" + Guid.NewGuid().ToString("N") + ".apk");
                try
                {
                    Toolbox.Run("adb", token, "-s", serial, "pull", path, temp);
                    string existing = Fingerprints(temp, token);
                    report.AppendLine("已安装证书 SHA-256    " + existing);
                    report.AppendLine("证书指纹    " + (existing == incoming ? "一致" : "不同"));
                }
                finally { File.Delete(temp); }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { report.AppendLine("未能完成冲突比对。" + ex.Message); }
        }
    }
}
