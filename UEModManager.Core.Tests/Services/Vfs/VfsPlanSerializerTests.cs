using Newtonsoft.Json.Linq;
using UEModManager.Models;
using UEModManager.Services.Vfs;

namespace UEModManager.Core.Tests.Services.Vfs;

public class VfsPlanSerializerTests
{
    [Fact]
    public void Serialize_UsesExactLauncherFieldNames_AndOmitsEmptyOptionals()
    {
        var json = VfsPlanSerializer.Serialize(new VfsPlanDocument
        {
            InstanceName = "abc",
            Mappings =
            [
                new VfsMapping(VfsMappingType.File, @"D:\r\a.esp", @"C:\g\Data\a.esp"),
                new VfsMapping(VfsMappingType.Directory, @"D:\o", @"C:\g\Data", CreateTarget: true),
            ],
            Launch = new VfsLaunchSpec(@"C:\g\game.exe"),
        });
        var root = JObject.Parse(json);

        // 启动器对未知字段一律报错，所以这里锁死完整的字段集合
        Assert.Equal(["schemaVersion", "instanceName", "logLevel", "mappings", "launch"],
            root.Properties().Select(p => p.Name));
        Assert.Equal(1, (int)root["schemaVersion"]!);
        Assert.Equal("warning", (string?)root["logLevel"]);

        var file = (JObject)root["mappings"]![0]!;
        Assert.Equal(["type", "source", "destination"], file.Properties().Select(p => p.Name));
        Assert.Equal("file", (string?)file["type"]);

        var dir = (JObject)root["mappings"]![1]!;
        Assert.Equal("directory", (string?)dir["type"]);
        Assert.True((bool)dir["createTarget"]!);

        Assert.Equal(["executable"], ((JObject)root["launch"]!).Properties().Select(p => p.Name));
    }

    [Fact]
    public void Serialize_IncludesOptionalsWhenSet()
    {
        var root = JObject.Parse(VfsPlanSerializer.Serialize(new VfsPlanDocument
        {
            InstanceName = "abc",
            LogLevel = "debug",
            LogFile = @"D:\logs\vfs.log",
            SkipFileSuffixes = [".mohidden"],
            Mappings = [new VfsMapping(VfsMappingType.File, @"D:\a", @"C:\b")],
            Launch = new VfsLaunchSpec(@"C:\g\game.exe", "-x \"y z\"", @"C:\g"),
        }));
        Assert.Equal(@"D:\logs\vfs.log", (string?)root["logFile"]);
        Assert.Equal(".mohidden", (string?)root["skipFileSuffixes"]![0]);
        Assert.Equal("-x \"y z\"", (string?)root["launch"]!["arguments"]);
        Assert.Equal(@"C:\g", (string?)root["launch"]!["workingDirectory"]);
    }

    [Fact]
    public void ParseReport_Running()
    {
        var report = VfsPlanSerializer.ParseReport("""
            { "schemaVersion": 1, "status": "running", "errorCode": "none", "rootProcessId": 1234,
              "rootExitCode": null, "processIds": [1234], "mappingsApplied": 5, "mappingFailures": [] }
            """);
        Assert.NotNull(report);
        Assert.Equal(VfsLaunchStatus.Running, report!.Status);
        Assert.Equal(1234, report.RootProcessId);
        Assert.Null(report.RootExitCode);
        Assert.Equal(5, report.MappingsApplied);
    }

    [Fact]
    public void ParseReport_ErrorWithDetails()
    {
        var report = VfsPlanSerializer.ParseReport("""
            { "status": "error", "errorCode": "pathCheckFailed", "message": "清单里有路径不存在",
              "win32Error": 0, "suspectedAntivirus": false,
              "planErrors": [ { "field": "mappings[0].source", "message": "文件不存在" } ],
              "mappingFailures": [ { "index": 1, "win32Error": 3 }, { "index": 2, "win32Error": 3 } ],
              "rootExitCode": 3221225477, "launcherVersion": "0.1.0", "usvfsVersion": "0.5.7.2" }
            """);
        Assert.NotNull(report);
        Assert.Equal(VfsLaunchStatus.Error, report!.Status);
        Assert.Equal(VfsLaunchErrorCode.PathCheckFailed, report.ErrorCode);
        Assert.Equal("mappings[0].source", report.PlanErrors[0].Field);
        Assert.Equal(2, report.MappingFailureCount);
        Assert.Equal(3221225477u, report.RootExitCode);
        Assert.Equal("0.5.7.2", report.UsvfsVersion);
    }

    [Fact]
    public void ParseReport_UnknownErrorCodeFromNewerLauncher_IsUnknown()
    {
        var report = VfsPlanSerializer.ParseReport("""{ "status": "error", "errorCode": "somethingNew" }""");
        Assert.Equal(VfsLaunchErrorCode.Unknown, report!.ErrorCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{ truncated")]
    [InlineData("""{ "status": "weird" }""")]
    [InlineData("""{ "errorCode": "none" }""")]
    public void ParseReport_Invalid_ReturnsNull(string json)
        => Assert.Null(VfsPlanSerializer.ParseReport(json));
}
