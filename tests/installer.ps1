$ErrorActionPreference = 'Stop'

# 只编译真实安装逻辑，设备、工具输出和签名比对均使用内存中的模拟数据。
$source = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\src\Installer.cs') -Raw -Encoding UTF8
$mock = @'
namespace AndroidTool
{
    /// <summary>
    /// 提供用于测试版本和证书比对的样例数据。
    /// </summary>
    internal static class ApkAnalysis
    {
        internal static string Field(string text, params string[] patterns)
        {
            return Regex.Match(text, patterns[0], RegexOptions.Multiline).Groups[1].Value.Trim();
        }
        internal static string Verify(string apk, CancellationToken token)
        {
            return "Signer #1 certificate SHA-256 digest: " + new string(apk == Toolbox.FileName ? 'a' : 'b', 64);
        }
    }

    /// <summary>
    /// 模拟 ADB，检查设备选择、参数和结果判断，全程不启动外部命令。
    /// </summary>
    public static class Toolbox
    {
        const string Serial = "serial-1";
        static readonly List<string> installs = new List<string>();
        static string scenario;
        internal static string FileName;

        internal static string Run(string tool, CancellationToken token, params string[] args)
        {
            token.ThrowIfCancellationRequested();
            if (tool == "aapt2") return "package: name='com.example.test' versionCode='3' versionName='1.2'";
            if (tool != "adb") throw new Exception("意外工具 " + tool);
            if (args[0] == "devices") return "List of devices attached\r\nserial-1 device model:Example_Phone\r\n" +
                "203.0.113.1:5555 device\r\nserial-2 offline\r\nserial-3 unauthorized\r\n";
            if (args[0] != "-s" || args[1] != Serial) throw new Exception("未使用所选设备序列号。");
            if (args[2] == "shell")
            {
                if (args[3] == "am") return "10";
                if (args[3] == "pm" && args[6] == "10") return "package:/app/test/base.apk";
                if (args[3] == "dumpsys") return "  versionName=1.3\n  versionCode=4 sdk=36";
            }
            if (args[2] == "pull") return "ok";
            if (args[2] != "install" || args.Last() != FileName) throw new Exception("命令或 APK 文件路径错误。");
            installs.Add(string.Join(" ", args.Skip(2).Take(args.Length - 3)));
            if (scenario == "unsupported" && args.Length == 6)
                throw new InvalidOperationException("Unknown option: --bypass-low-target-sdk-block");
            if (scenario == "other") throw new InvalidOperationException("Unknown option: -x");
            if (scenario == "conflict") throw new InvalidOperationException("Failure [INSTALL_FAILED_VERSION_DOWNGRADE]");
            if (scenario == "empty") return "";
            if (scenario == "nonzero") throw new InvalidOperationException("Success");
            return "Performing Streamed Install\r\nSuccess\r\n";
        }

        public static void Check(string file)
        {
            FileName = file;
            var token = CancellationToken.None;
            string tip;
            var devices = Installer.Devices(token, out tip);
            if (devices.Count != 2 || !devices[Serial].Contains("Example Phone") || !tip.Contains("未授权") || !tip.Contains("离线"))
                throw new Exception("设备列表或提示错误。");
            try { Installer.Install("serial-2", file, false, token); throw new Exception("未阻止向断开的设备安装。"); }
            catch (InvalidOperationException) { }
            if (installs.Count != 0) throw new Exception("断开后误选了其他设备。");
            foreach (bool legacy in new[] { false, true })
                if (!Installer.Install(Serial, file, legacy, token).Contains("安装成功")) throw new Exception("未识别安装成功。");
            scenario = "unsupported";
            if (!Installer.Install(Serial, file, false, token).Contains("安装成功")) throw new Exception("兼容回退失败。");
            if (string.Join("|", installs) != "install -r --bypass-low-target-sdk-block|install -r -t|install -r --bypass-low-target-sdk-block|install -r")
                throw new Exception("安装命令参数错误。");
            foreach (string test in new[] { "other", "empty", "nonzero", "conflict" })
            {
                scenario = test;
                int before = installs.Count;
                try { Installer.Install(Serial, file, false, token); throw new Exception("误报安装成功 " + test); }
                catch (InvalidOperationException ex)
                {
                    if (test == "conflict" && (!ex.Message.Contains("不同") || !ex.Message.Contains("1.3") ||
                        !ex.Message.Contains("INSTALL_FAILED_VERSION_DOWNGRADE"))) throw;
                }
                if (installs.Count != before + 1) throw new Exception("意外重试 " + test);
            }
            try { Installer.Install(Serial, file, true, new CancellationToken(true)); throw new Exception("取消失败。"); }
            catch (OperationCanceledException) { }
        }
    }
}
'@
Add-Type -TypeDefinition ($source + [Environment]::NewLine + $mock) -Language CSharp
$apk = Join-Path ([IO.Path]::GetTempPath()) ("安装测试 & " + [Guid]::NewGuid() + '.apk')
[IO.File]::Open($apk, [IO.FileMode]::CreateNew).Dispose()
try {
    [AndroidTool.Toolbox]::Check($apk)
    Write-Host '安装回归测试通过。全程使用模拟数据，未连接设备。'
} finally {
    [IO.File]::Delete($apk)
}
