using System;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace AndroidTool
{
    /// <summary>
    /// 只读分析 APK，供窗口和拖放脚本共用。
    /// </summary>
    internal static class ApkAnalysis
    {
        internal static string Run(string action, string apk, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            switch (action)
            {
                case "info":
                    return PackageInfo(Toolbox.Run("aapt2", token, "dump", "badging", apk));
                case "verify":
                    return SignatureReport(apk, token);
                case "cert":
                    return Certificates(apk, token);
                case "permissions":
                    string data = Toolbox.Run("aapt2", token, "dump", "permissions", apk);
                    int count = Regex.Matches(data, @"(?m)^uses-permission(?:-sdk-\d+)?:").Count;
                    return "申请权限共 " + count + " 项\r\n\r\n" + data.Trim();
                case "manifest":
                    return Toolbox.Run("aapt2", token, "dump", "xmltree", apk, "--file", "AndroidManifest.xml").Trim();
                case "hash":
                    return FileHashes(apk, token);
                case "align":
                    try
                    {
                        Toolbox.Run("zipalign", token, "-c", "4", apk);
                        return "4 字节对齐检查通过。\r\n\r\nzipalign -c 4 仅检查未压缩条目的对齐情况，原文件未修改。";
                    }
                    catch (InvalidOperationException ex)
                    {
                        throw new InvalidOperationException("4 字节对齐检查未通过或工具运行失败。\r\n" + ex.Message, ex);
                    }
                case "contents":
                    try { return Contents(apk, token); }
                    catch (InvalidDataException ex)
                    {
                        throw new InvalidDataException("无法读取 APK 结构，请检查文件是否完整。\r\n" + ex.Message, ex);
                    }
                default:
                    throw new ArgumentException("不支持的 APK 操作 " + action);
            }
        }

        internal static string Field(string data, params string[] patterns)
        {
            foreach (string pattern in patterns)
            {
                Match match = Regex.Match(data, pattern, RegexOptions.Multiline);
                if (match.Success && match.Groups[1].Value.Trim().Length > 0)
                    return match.Groups[1].Value.Trim();
            }
            return "未声明";
        }

        private static string PackageInfo(string data)
        {
            string header = Field(data, @"^package: (.+)");
            string name = Field(header, @"^name='([^']+)'");
            if (name == "未声明")
                throw new InvalidDataException("未能从 aapt2 输出中读取包名。\r\n" + data.Trim());
            string label = Field(data, @"^application-label-zh-CN:'(.*)'", @"^application-label-zh-Hans:'(.*)'",
                @"^application-label-zh:'(.*)'", @"^application-label:'(.*)'", @"^application: label='([^']+)'");
            bool debug = Regex.IsMatch(data, @"(?m)^application-debuggable\b");
            return String.Join("\r\n", new[] {
                "应用名称    " + label,
                "应用包名    " + name,
                "版本名称    " + Field(header, @"\bversionName='([^']+)'"),
                "版本编号    " + Field(header, @"\bversionCode='([^']+)'"),
                "最低 SDK    " + Field(data, @"^(?:minSdkVersion|sdkVersion):'([^']+)'"),
                "目标 SDK    " + Field(data, @"^targetSdkVersion:'([^']+)'"),
                "允许调试    " + (debug ? "是" : "否"),
                "启动入口    " + Field(data, @"^launchable-activity: name='([^']+)'"),
                "支持架构    " + Field(data, @"^native-code: (.+)").Replace("'", "")
            });
        }

        // 安装诊断需要读取原始证书指纹，中文摘要仅用于展示。
        internal static string Verify(string apk, CancellationToken token)
        {
            return Toolbox.Run("apksigner", token, "verify", "--verbose", "--print-certs", apk);
        }

        private static string SignatureReport(string apk, CancellationToken token)
        {
            string data;
            try { data = Verify(apk, token); }
            catch (InvalidOperationException ex)
            {
                throw new InvalidOperationException("签名验证未通过或工具运行失败。\r\n" + ex.Message, ex);
            }
            string[] schemes = Regex.Matches(data, @"(?m)^Verified using (v[\d.]+) [^\r\n]+: true\b")
                .Cast<Match>().Select(m => m.Groups[1].Value).ToArray();
            var report = new StringBuilder("APK 签名验证通过。");
            if (schemes.Length > 0)
                report.Append("\r\n签名方案    ").Append(String.Join("、", schemes));
            int warnings = Regex.Matches(data, @"(?m)^WARNING:").Count;
            if (warnings > 0)
                report.AppendFormat("\r\n工具返回 {0} 条警告，详见下方原文。", warnings);
            return report.Append("\r\n\r\n").Append(data.Trim()).ToString();
        }

        private static string Certificates(string apk, CancellationToken token)
        {
            // 禁用默认密钥库读取，兼容未创建用户密钥库的 JDK 17 环境。
            string result = Toolbox.Run("keytool", token, "-J-Duser.language=zh", "-J-Duser.country=CN",
                "-printcert", "-jarfile", apk, "-keystore", "NONE").Trim();
            if (Regex.IsMatch(result, @"(?im)^(?:不是已签名的\s*jar\s*文件|Not a signed jar file)"))
                return "keytool 未发现 JAR（v1）签名，已改用 apksigner 检查 APK 签名。\r\n\r\n" +
                    SignatureReport(apk, token);
            return "JAR（v1）签名证书\r\n\r\n" + result;
        }

        private static string FileHashes(string apk, CancellationToken token)
        {
            using (var stream = File.OpenRead(apk))
            using (var sha256 = SHA256.Create())
            using (var sha1 = SHA1.Create())
            using (var md5 = MD5.Create())
            {
                var algorithms = new HashAlgorithm[] { sha256, sha1, md5 };
                var buffer = new byte[128 * 1024];
                int count;
                while ((count = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    foreach (var algorithm in algorithms)
                        algorithm.TransformBlock(buffer, 0, count, null, 0);
                }
                foreach (var algorithm in algorithms)
                    algorithm.TransformFinalBlock(buffer, 0, 0);
                return String.Format("文件大小    {0}（{1:N0} 字节）\r\n\r\nSHA-256    {2}\r\nSHA-1      {3}\r\nMD5        {4}" +
                    "\r\n\r\n以上为整个文件的校验值。核对签名证书请使用签名验证。", Size(stream.Length),
                    stream.Length, Hex(sha256), Hex(sha1), Hex(md5));
            }
        }

        private static string Hex(HashAlgorithm algorithm)
        {
            return BitConverter.ToString(algorithm.Hash).Replace("-", "");
        }

        internal static string Size(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1048576) return (bytes / 1024d).ToString("0.##", CultureInfo.InvariantCulture) + " KiB";
            return (bytes / 1048576d).ToString("0.##", CultureInfo.InvariantCulture) + " MiB";
        }

        private static string Category(ZipArchiveEntry entry)
        {
            string path = entry.FullName;
            if (path.EndsWith(".dex", StringComparison.OrdinalIgnoreCase)) return "DEX";
            if (path.StartsWith("lib/", StringComparison.Ordinal) && path.EndsWith(".so", StringComparison.Ordinal))
                return "SO  " + path.Split('/')[1];
            if (path.StartsWith("assets/", StringComparison.Ordinal)) return "assets";
            if (path.StartsWith("res/", StringComparison.Ordinal) || path == "resources.arsc") return "资源";
            return "其他";
        }

        private static string Contents(string apk, CancellationToken token)
        {
            using (var stream = File.OpenRead(apk))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                if (zip.GetEntry("AndroidManifest.xml") == null)
                    throw new InvalidDataException("压缩包中没有 AndroidManifest.xml，请检查 APK 文件。");
                var files = zip.Entries.Where(e => e.Name.Length > 0).ToArray();
                var report = new StringBuilder();
                report.AppendFormat("APK 大小    {0}\r\n包内文件    {1:N0} 个\r\n展开大小    {2}\r\n",
                    Size(stream.Length), files.Length, Size(files.Sum(e => e.Length)));
                report.AppendLine().AppendLine("分类占用（按压缩后大小排序，不含 ZIP 结构及签名块）");
                var groups = files.GroupBy(Category).Select(g => new {
                    Name = g.Key, Count = g.Count(), Bytes = g.Sum(e => e.CompressedLength)
                });
                foreach (var group in groups.OrderByDescending(g => g.Bytes))
                {
                    token.ThrowIfCancellationRequested();
                    report.AppendFormat("{0,12}    {1,5} 个    {2}\r\n", Size(group.Bytes), group.Count, group.Name);
                }
                report.AppendLine().AppendLine("较大文件（按压缩后大小排序，最多 12 个）");
                foreach (var entry in files.OrderByDescending(e => e.CompressedLength).Take(12))
                {
                    token.ThrowIfCancellationRequested();
                    report.AppendFormat("{0,12}    {1}\r\n", Size(entry.CompressedLength), entry.FullName);
                }
                return report.ToString().TrimEnd();
            }
        }
    }
}
