using System.Text.Json;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Core.Options;

namespace Scada.Core.Tests;

public class ScadaSettingsValidationTests
{
    [Fact]
    public void DefaultsAreValid()
    {
        Assert.Empty(ScadaSettingsValidation.Validate(new ScadaSettings()));
    }

    [Fact]
    public void LegacyJsonWithoutRealtimeCapacityKeysUsesHistoricalQueueDefaults()
    {
        var settings = JsonSerializer.Deserialize<ScadaSettings>("""{"SiteName":"legacy-project"}""",
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

        Assert.Equal(20_000, settings.RealtimeBusSubscriberCapacity);
        Assert.Equal(100_000, settings.RealtimeBusHistoryCapacity);
        Assert.Equal(4_096, settings.RealtimeBusHistoryGapCapacity);
        Assert.Equal(65_536, settings.RealtimeBusEdgeJournalCapacity);
        Assert.Equal(4_096, settings.RealtimeBusHistoryDeferralCapacity);
        Assert.Empty(ScadaSettingsValidation.Validate(settings));
    }

    [Fact]
    public void NonPositiveRealtimeBusCapacitiesAreReportedTogether()
    {
        var settings = new ScadaSettings
        {
            RealtimeBusSubscriberCapacity = 0,
            RealtimeBusHistoryCapacity = -1,
            RealtimeBusHistoryGapCapacity = 0,
            RealtimeBusEdgeJournalCapacity = 10_000_001,
            RealtimeBusHistoryDeferralCapacity = 0
        };

        var codes = ScadaSettingsValidation.Validate(settings).Select(x => x.Code).ToArray();

        Assert.Contains("settings.RealtimeBusSubscriberCapacity", codes);
        Assert.Contains("settings.RealtimeBusHistoryCapacity", codes);
        Assert.Contains("settings.RealtimeBusHistoryGapCapacity", codes);
        Assert.Contains("settings.RealtimeBusEdgeJournalCapacity", codes);
        Assert.Contains("settings.RealtimeBusHistoryDeferralCapacity", codes);
    }

    [Theory]
    [InlineData(0.0, RealtimeCapacityLevel.Normal)]
    [InlineData(0.5999, RealtimeCapacityLevel.Normal)]
    [InlineData(0.60, RealtimeCapacityLevel.Attention)]
    [InlineData(0.7999, RealtimeCapacityLevel.Attention)]
    [InlineData(0.80, RealtimeCapacityLevel.Warning)]
    [InlineData(0.9499, RealtimeCapacityLevel.Warning)]
    [InlineData(0.95, RealtimeCapacityLevel.Critical)]
    [InlineData(1.0, RealtimeCapacityLevel.Critical)]
    [InlineData(double.NaN, RealtimeCapacityLevel.Normal)]
    public void RealtimeCapacityLevelUsesSixtyEightyNinetyFiveThresholds(double usage, RealtimeCapacityLevel expected) =>
        Assert.Equal(expected, RealtimeCapacityPolicy.Classify(usage));

    [Fact]
    public void ZeroConcurrencyAndNegativeRetentionAreReportedTogether()
    {
        var settings = new ScadaSettings
        {
            HistoryQueryMaxConcurrent = 0,
            HistoryRetentionMonths = -1,
            PushIntervalMs = 0,
            ConfigRefreshSeconds = 0
        };

        var codes = ScadaSettingsValidation.Validate(settings).Select(x => x.Code).ToArray();

        Assert.Contains("settings.HistoryQueryMaxConcurrent", codes);
        Assert.Contains("settings.HistoryRetentionMonths", codes);
        Assert.Contains("settings.PushIntervalMs", codes);
        Assert.Contains("settings.ConfigRefreshSeconds", codes);
    }

    [Fact]
    public void ControlFeedbackPollIntervalMustBeInRange()
    {
        Assert.Contains(ScadaSettingsValidation.Validate(new ScadaSettings { ControlFeedbackPollMs = 0 }), x => x.Code == "settings.ControlFeedbackPollMs");
        Assert.Contains(ScadaSettingsValidation.Validate(new ScadaSettings { ControlFeedbackPollMs = 60_001 }), x => x.Code == "settings.ControlFeedbackPollMs");
        Assert.Empty(ScadaSettingsValidation.Validate(new ScadaSettings { ControlFeedbackPollMs = 20 }));
    }

    [Fact]
    public void HistoryGovernanceSettingsAreValidatedInRange()
    {
        Assert.Empty(ScadaSettingsValidation.Validate(new ScadaSettings
        {
            HistoryArchiveEnabled = true,
            HistoryArchiveGranularity = HistoryArchiveGranularity.Day,
            HistoryArchiveAfterDays = 3650,
            HistoryArchiveRetentionMonths = 1200,
            HistoryArchiveSizeWarnGb = 250,
            HistoryCleanupBackupKeep = 100,
            HistoryCleanupPreviewValidMinutes = 1440
        }));

        var settings = new ScadaSettings
        {
            HistoryArchiveAfterDays = 0,
            HistoryArchiveRetentionMonths = -1,
            HistoryArchiveSizeWarnGb = -1,
            HistoryCleanupBackupKeep = 0,
            HistoryCleanupPreviewValidMinutes = 0,
            HistoryArchiveRoot = "bad\0path"
        };
        var codes = ScadaSettingsValidation.Validate(settings).Select(x => x.Code).ToArray();
        Assert.Contains("settings.HistoryArchiveAfterDays", codes);
        Assert.Contains("settings.HistoryArchiveRetentionMonths", codes);
        Assert.Contains("settings.HistoryArchiveSizeWarnGb", codes);
        Assert.Contains("settings.HistoryCleanupBackupKeep", codes);
        Assert.Contains("settings.HistoryCleanupPreviewValidMinutes", codes);
        Assert.Contains("settings.HistoryArchiveRoot", codes);
    }

    [Fact]
    public void AnalysisBudgetCannotExceedQueryBudget()
    {
        var settings = new ScadaSettings { HistoryQueryMaxReadPoints = 1000, HistoryAnalysisMaxPoints = 2000 };

        var issue = Assert.Single(ScadaSettingsValidation.Validate(settings));

        Assert.Equal(nameof(ScadaSettings.HistoryAnalysisMaxPoints), issue.Field);
    }

    [Fact]
    public void SpoolCapacityMustFitAtLeastOneSegment()
    {
        var settings = new ScadaSettings { HistorySpoolMaxBytes = 1024, HistorySpoolSegmentBytes = 4096 };

        Assert.Contains(ScadaSettingsValidation.Validate(settings), x => x.Code == "settings.HistorySpoolMaxBytes");
    }

    [Theory]
    [InlineData("Directory", null, "Endpoint", "Bucket")]
    [InlineData("S3", "D:\\backups", null, "bucket")]
    [InlineData("Ftp", null, null, null)]
    public void BackupTargetsRequireTheirEndpoint(string type, string? path, string? endpoint, string? bucket)
    {
        var settings = new ScadaSettings
        {
            BackupTargets = [new BackupTargetOptions { Name = "t", Type = type, Path = path, Endpoint = endpoint, Bucket = bucket }]
        };

        var issue = Assert.Single(ScadaSettingsValidation.Validate(settings));

        Assert.StartsWith("settings.backup", issue.Code);
    }

    [Fact]
    public void UnknownShiftTimeZoneFailsFast()
    {
        var settings = new ScadaSettings { ShiftTimeZone = "Mars/Olympus" };

        Assert.Contains(ScadaSettingsValidation.Validate(settings), x => x.Code == "settings.shiftTimeZone");
    }

    [Fact]
    public void NotificationRetryCeilingCannotBeBelowBase()
    {
        var settings = new ScadaSettings { NotificationRetryBaseSec = 60, NotificationRetryMaxSec = 30 };

        Assert.Contains(ScadaSettingsValidation.Validate(settings), x => x.Code == "settings.NotificationRetryMaxSec");
    }

    [Fact]
    public void DesktopClientRangesAndVersionFormatAreValidated()
    {
        var settings = new ScadaSettings
        {
            DesktopClient = new DesktopClientOptions
            {
                HeartbeatSeconds = 1,
                OnlineThresholdSeconds = 5,
                MinimumVersion = "not-a-version",
                LatestVersion = "1.0.0",
                DownloadUrl = "javascript:alert(1)"
            }
        };

        var codes = ScadaSettingsValidation.Validate(settings).Select(x => x.Code).ToArray();

        Assert.Contains("settings.DesktopClient.HeartbeatSeconds", codes);
        Assert.Contains("settings.DesktopClient.OnlineThresholdSeconds", codes);
        Assert.Contains("settings.desktopClient.minimumVersion", codes);
        Assert.Contains("settings.desktopClient.downloadUrl", codes);
    }

    [Fact]
    public void LatestDesktopVersionCannotBeBelowMinimum()
    {
        var settings = new ScadaSettings
        {
            DesktopClient = new DesktopClientOptions { MinimumVersion = "2.0.0", LatestVersion = "1.9.0" }
        };

        Assert.Contains(ScadaSettingsValidation.Validate(settings), x => x.Code == "settings.desktopClient.versionOrder");
    }
    [Fact]
    public void ReverseProxyRequiresTrustedProxies()
    {
        var settings = new ScadaSettings { ReverseProxy = new ReverseProxyOptions { Enabled = true } };
        Assert.Contains(ScadaSettingsValidation.Validate(settings), x => x.Code == "settings.reverseProxy.knownProxies");
    }

    [Fact]
    public void ReverseProxyRejectsUnparsableAddress()
    {
        var settings = new ScadaSettings
        {
            ReverseProxy = new ReverseProxyOptions { Enabled = true, KnownProxies = ["not-an-ip"] }
        };
        Assert.Contains(ScadaSettingsValidation.Validate(settings), x => x.Code == "settings.reverseProxy.knownProxies");
    }

    [Fact]
    public void ReverseProxyAcceptsExplicitAddresses()
    {
        var settings = new ScadaSettings
        {
            ReverseProxy = new ReverseProxyOptions { Enabled = true, KnownProxies = ["10.0.0.5", "127.0.0.1"] }
        };
        Assert.Empty(ScadaSettingsValidation.Validate(settings));
    }

    [Fact]
    public void HmiComponentRootRejectsInvalidPathCharacters()
    {
        var settings = new ScadaSettings { HmiComponentRoot = "bad\0path" };

        Assert.Contains(ScadaSettingsValidation.Validate(settings), x => x.Code == "settings.hmiComponentRoot");
    }
}
