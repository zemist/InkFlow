using InkFlow.Platform.Updates;

namespace InkFlow.Platform.Tests.Updates;

public sealed class PortableAppUpdaterTests
{
    [Fact]
    public void IsSingleFilePortableExecutable_DistinguishesPortableExeFromMultiFileDevBuild()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"inkflow-portable-detect-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string portableDir = Path.Combine(tempDir, "portable");
            Directory.CreateDirectory(portableDir);
            string portableExe = Path.Combine(portableDir, "InkFlow.exe");
            File.WriteAllBytes(portableExe, [(byte)'M', (byte)'Z']);

            Assert.True(PortableAppUpdater.IsSingleFilePortableExecutable(portableExe));

            string devDir = Path.Combine(tempDir, "dev");
            Directory.CreateDirectory(devDir);
            string devExe = Path.Combine(devDir, "InkFlow.exe");
            string devDll = Path.Combine(devDir, "InkFlow.dll");
            File.WriteAllBytes(devExe, [(byte)'M', (byte)'Z']);
            File.WriteAllBytes(devDll, [0x01, 0x02]);

            Assert.False(PortableAppUpdater.IsSingleFilePortableExecutable(devExe));
            Assert.False(PortableAppUpdater.IsSingleFilePortableExecutable(Path.Combine(devDir, "dotnet.exe")));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void WriteInPlaceUpdateScript_EscapesQuotesAndIncludesRollbackLogic()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"inkflow-upd-script-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            using var updater = new PortableAppUpdater(
                new Version(1, 1, 0),
                updatesDirectory: tempDir,
                currentExecutablePath: Path.Combine(tempDir, "Teacher's InkFlow.exe"),
                currentProcessId: 4242);

            string staged = Path.Combine(tempDir, "InkFlow-1.2.0.exe");
            string target = Path.Combine(tempDir, "Teacher's InkFlow.exe");
            string scriptPath = updater.WriteInPlaceUpdateScript(staged, target, 4242);

            Assert.True(File.Exists(scriptPath));
            string content = File.ReadAllText(scriptPath);
            Assert.Contains("$targetPid = 4242", content);
            Assert.Contains("Teacher''s InkFlow.exe", content);
            Assert.Contains("Move-Item -LiteralPath $target -Destination $backup -Force", content);
            Assert.Contains("Move-Item -LiteralPath $staged -Destination $target -Force", content);
            Assert.Contains("Start-Process -FilePath $target", content);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
