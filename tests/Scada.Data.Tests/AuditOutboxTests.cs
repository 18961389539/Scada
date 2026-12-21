using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Data.Auditing;
using Scada.Data.Infrastructure;

namespace Scada.Data.Tests;

/// <summary>
/// 审计必须与配置写入同事务落库：进程崩溃、运行库被锁都不能让"配置改了但没痕迹"发生。
/// 这里同时锁定三件事：发件箱行随业务提交、创建后主键能回填、运行库不可用时业务写入仍然成功。
/// </summary>
public sealed class AuditOutboxTests
{
    [Fact]
    public async Task CreateWritesOneAuditRowWithTheGeneratedId()
    {
        using var root = new TempRoot();
        await using var provider = Build(root.Path("scada.db"), root.Path("runtime.db"), migrateRuntime: true);

        var deviceId = await CreateDeviceAsync(provider, "审计发件箱设备");

        await using var runtime = await RuntimeAsync(provider);
        var log = await runtime.OperationLogs.AsNoTracking().SingleAsync();
        Assert.Equal("创建设备：审计发件箱设备", log.Action);
        Assert.Equal("Device", log.TargetType);
        // 主键是 INSERT 之后才有的：发件箱行必须被回填，否则前端"查看对象"点不过去。
        Assert.Equal(deviceId.ToString(), log.TargetId);
        Assert.Contains("\"op\":\"create\"", log.Details);

        await using var config = await ConfigAsync(provider);
        // 内联投递刻意不删发件箱行（删行要抢配置库写锁，端点事务未提交时会卡到命令超时）。
        Assert.Equal(1, await config.AuditOutbox.CountAsync());
        // 后台补跑一轮：按 SourceId 查重后安全删行，不会写出重复审计。
        Assert.True(await provider.GetRequiredService<AuditOutboxDrainer>().DrainAsync(10, 2, CancellationToken.None));
        Assert.Equal(0, await config.AuditOutbox.CountAsync());
        Assert.Equal(1, await runtime.OperationLogs.CountAsync());
    }

    [Fact]
    public async Task UpdateWritesDiffAgainstThePersistedValues()
    {
        using var root = new TempRoot();
        await using var provider = Build(root.Path("scada.db"), root.Path("runtime.db"), migrateRuntime: true);
        var deviceId = await CreateDeviceAsync(provider, "待改设备");

        await using (var config = await ConfigAsync(provider))
        {
            var device = await config.Devices.SingleAsync(x => x.Id == deviceId);
            device.PollIntervalMs = 2500;
            await config.SaveChangesAsync();
        }

        await using var runtime = await RuntimeAsync(provider);
        var update = await runtime.OperationLogs.AsNoTracking().SingleAsync(x => x.Action == "修改设备：待改设备");
        Assert.Contains("\"pollIntervalMs\"", update.Details);
        Assert.Contains("\"op\":\"update\"", update.Details);
        Assert.Equal(deviceId.ToString(), update.TargetId);
    }

    [Fact]
    public async Task ManualAuditUsesTheSameOutboxAndFillsTheGeneratedId()
    {
        using var root = new TempRoot();
        await using var provider = Build(root.Path("scada.db"), root.Path("runtime.db"), migrateRuntime: true);

        int shiftId;
        await using (var config = await ConfigAsync(provider))
        {
            var shift = new DutyShift { Name = "手工审计班次", StartMinute = 0, EndMinute = 480, Days = 62, Enabled = true };
            config.DutyShifts.Add(shift);
            // 模拟业务化文案：实体本身不走 IAuditedEntity 自动审计，手工入队也必须与配置同事务。
            AuditOutbox.Enqueue(config, new OperationLog
            {
                UserName = "operator", Ts = 1, Action = "手工审计：班次", Result = "成功", TargetType = "DutyShift"
            }, () => shift.Id);
            await config.SaveChangesAsync();
            shiftId = shift.Id;
        }

        await using var runtime = await RuntimeAsync(provider);
        var log = await runtime.OperationLogs.AsNoTracking().SingleAsync(x => x.Action == "手工审计：班次");
        Assert.Equal(shiftId.ToString(), log.TargetId);

        await using var verify = await ConfigAsync(provider);
        Assert.Equal(1, await verify.AuditOutbox.CountAsync());
        Assert.True(await provider.GetRequiredService<AuditOutboxDrainer>().DrainAsync(10, 2, CancellationToken.None));
        Assert.Equal(0, await verify.AuditOutbox.CountAsync());
        Assert.Equal(1, await runtime.OperationLogs.CountAsync(x => x.Action == "手工审计：班次"));
    }

    [Fact]
    public async Task ManualAuditSurvivesAnUnreachableRuntimeDatabase()
    {
        using var root = new TempRoot();
        File.WriteAllText(root.Path("blocked"), "not a directory");
        var blocked = System.IO.Path.Combine(root.Root, "blocked", "runtime.db");
        await using var provider = Build(root.Path("scada.db"), blocked, migrateRuntime: false);

        await using var config = await ConfigAsync(provider);
        var shift = new DutyShift { Name = "运行库不可用手工班次", StartMinute = 0, EndMinute = 480, Days = 62, Enabled = true };
        config.DutyShifts.Add(shift);
        AuditOutbox.Enqueue(config, new OperationLog
        {
            UserName = "operator", Ts = 1, Action = "手工审计：运行库不可用", Result = "成功", TargetType = "DutyShift"
        }, () => shift.Id);
        await config.SaveChangesAsync();

        Assert.True(shift.Id > 0);
        var pending = await config.AuditOutbox.AsNoTracking().SingleAsync();
        Assert.Contains("运行库不可用", pending.Payload);
        Assert.Equal(0, pending.Attempts);
    }

    [Fact]
    public async Task ConfigSaveSurvivesAnUnreachableRuntimeDatabase()
    {
        using var root = new TempRoot();
        // 用一个普通文件当父目录：SQLite 打不开 runtime.db，模拟运行库不可用/被锁死。
        File.WriteAllText(root.Path("blocked"), "not a directory");
        var blocked = System.IO.Path.Combine(root.Root, "blocked", "runtime.db");
        await using var provider = Build(root.Path("scada.db"), blocked, migrateRuntime: false);

        var deviceId = await CreateDeviceAsync(provider, "运行库不可用");

        Assert.True(deviceId > 0);
        await using var config = await ConfigAsync(provider);
        var pending = await config.AuditOutbox.AsNoTracking().SingleAsync();
        Assert.Contains("运行库不可用", pending.Payload);
        // 内联投递失败时连退避都不写：写退避要抢配置库写锁，会把业务保存拖到命令超时。
        // 退避由后台服务负责，这里只保证行没丢、还在发件箱里。
        Assert.Equal(0, pending.Attempts);
    }

    [Fact]
    public async Task SaveInsideAnExplicitTransactionDoesNotWaitForTheOutbox()
    {
        using var root = new TempRoot();
        await using var provider = Build(root.Path("scada.db"), root.Path("runtime.db"), migrateRuntime: true);
        await using var config = await ConfigAsync(provider);
        await using var transaction = await config.Database.BeginTransactionAsync();
        config.Devices.Add(new Device { Name = "事务内保存", Protocol = ProtocolType.ModbusTcp, Host = "127.0.0.1" });

        var watch = System.Diagnostics.Stopwatch.StartNew();
        await config.SaveChangesAsync();
        watch.Stop();

        // 拦截器是在 SaveChangesAsync 里做内联投递的，此时端点事务还没提交。
        // 只要内联路径去写配置库（删发件箱行或写退避），就会等这把写锁到命令超时，
        // 表现成集成请求 30 秒超时。修复后内联只读配置库、只写运行库。
        Assert.True(watch.Elapsed.TotalSeconds < 3, $"配置保存被审计投递拖住 {watch.Elapsed.TotalSeconds:0.0} 秒");
        Assert.Single(await config.AuditOutbox.AsNoTracking().ToListAsync());
        await transaction.CommitAsync();
    }

    [Fact]
    public async Task RedeliveryOfTheSameOutboxRowDoesNotDuplicateTheAudit()
    {
        using var root = new TempRoot();
        await using var provider = Build(root.Path("scada.db"), root.Path("runtime.db"), migrateRuntime: true);
        var drainer = provider.GetRequiredService<AuditOutboxDrainer>();
        var payload = System.Text.Json.JsonSerializer.Serialize(new OperationLog
        {
            UserName = "system", Ts = 1, Action = "测试：重复投递", Result = "成功", TargetType = "Device", TargetId = "7"
        });

        await InsertOutboxAsync(provider, 42, payload);
        Assert.True(await drainer.DrainAsync(10, 2, CancellationToken.None));

        // 模拟"投递成功但删行前崩溃"：同一行（同 Id）重新出现。
        await InsertOutboxAsync(provider, 42, payload);
        Assert.True(await drainer.DrainAsync(10, 2, CancellationToken.None));

        await using var runtime = await RuntimeAsync(provider);
        Assert.Equal(1, await runtime.OperationLogs.CountAsync(x => x.Action == "测试：重复投递"));
        await using var config = await ConfigAsync(provider);
        Assert.Equal(0, await config.AuditOutbox.CountAsync());
    }

    [Fact]
    public async Task DrainerRecordsDeliveryHealthForTheHealthEndpoint()
    {
        using var root = new TempRoot();
        await using var provider = Build(root.Path("scada.db"), root.Path("runtime.db"), migrateRuntime: true);
        var drainer = provider.GetRequiredService<AuditOutboxDrainer>();
        var state = provider.GetRequiredService<AuditOutboxHealthState>();

        Assert.Equal(0, state.Snapshot().ConsecutiveFailures);
        Assert.True(await drainer.DrainAsync(10, 2, CancellationToken.None));

        var healthy = state.Snapshot();
        Assert.True(healthy.LastSuccessTs > 0);
        Assert.Equal(0, healthy.LastFailureTs);
        Assert.Null(healthy.LastError);
    }

    [Fact]
    public async Task DrainerCountsConsecutiveFailuresSoHealthCanWarn()
    {
        using var root = new TempRoot();
        File.WriteAllText(root.Path("blocked"), "not a directory");
        var blocked = System.IO.Path.Combine(root.Root, "blocked", "runtime.db");
        await using var provider = Build(root.Path("scada.db"), blocked, migrateRuntime: false);
        // 空批次会被当成成功，发件箱里必须有待投递行才能走到运行库写入。
        await InsertOutboxAsync(provider, 7, System.Text.Json.JsonSerializer.Serialize(new OperationLog
        {
            UserName = "system", Ts = 1, Action = "测试：投递健康", Result = "成功", TargetType = "Device", TargetId = "1"
        }));

        var drainer = provider.GetRequiredService<AuditOutboxDrainer>();
        var state = provider.GetRequiredService<AuditOutboxHealthState>();

        Assert.False(await drainer.DrainAsync(10, 2, CancellationToken.None));
        var failed = state.Snapshot();
        Assert.Equal(1, failed.ConsecutiveFailures);
        Assert.True(failed.LastFailureTs > 0);
        Assert.False(string.IsNullOrWhiteSpace(failed.LastError));
    }

    [Fact]
    public async Task BusinessCommitSurvivesUnwritableAuditThenRecoveryWritesExactlyOneAudit()
    {
        using var root = new TempRoot();
        File.WriteAllText(root.Path("blocked"), "not a directory");
        var blocked = System.IO.Path.Combine(root.Root, "blocked", "runtime.db");
        await using var provider = Build(root.Path("scada.db"), blocked, migrateRuntime: false);

        // 1. 模拟业务提交时运行库（审计投递目标）暂不可写：配置保存成功、审计留在发件箱。
        var deviceId = await CreateDeviceAsync(provider, "审计恢复设备");
        Assert.True(deviceId > 0);
        await using (var config = await ConfigAsync(provider))
        {
            var pending = await config.AuditOutbox.AsNoTracking().SingleAsync();
            Assert.True(pending.CreatedTs > 0);
            Assert.Contains("审计恢复设备", pending.Payload);
        }

        // 2. 后台投递也失败：最老积压时间与条数要在健康快照里可见（即使行已被退避推到未来）。
        var drainer = provider.GetRequiredService<AuditOutboxDrainer>();
        var state = provider.GetRequiredService<AuditOutboxHealthState>();
        Assert.False(await drainer.DrainAsync(10, 2, CancellationToken.None));
        await using (var config = await ConfigAsync(provider))
        {
            var createdTs = await config.AuditOutbox.AsNoTracking().Select(x => x.CreatedTs).SingleAsync();
            var snapshot = state.Snapshot();
            Assert.Equal(1, snapshot.PendingCount);
            Assert.Equal(createdTs, snapshot.OldestPendingTs);
        }

        // 3. 运行库恢复可用（迁移到最新），清掉上一轮失败留下的退避时间。
        File.Delete(root.Path("blocked"));
        Directory.CreateDirectory(root.Path("blocked"));
        await using (var runtime = await RuntimeAsync(provider))
        {
            await runtime.Database.MigrateAsync();
        }
        await using (var config = await ConfigAsync(provider))
        {
            await config.Database.ExecuteSqlAsync($"UPDATE AuditOutbox SET NextAttemptTs = 0");
        }

        // 4. 恢复后的第一条路径（内联式只投递不删行）与后台补投各跑一次：
        //    同一事件只能落一份审计，且发件箱清空后积压水位归零。
        Assert.True(await drainer.TryDrainAsync(10, 2, CancellationToken.None));
        Assert.True(await drainer.DrainAsync(10, 2, CancellationToken.None));
        Assert.True(await drainer.DrainAsync(10, 2, CancellationToken.None));

        await using (var runtime = await RuntimeAsync(provider))
        {
            Assert.Equal(1, await runtime.OperationLogs.CountAsync(x => x.Action == "创建设备：审计恢复设备"));
        }
        await using (var config = await ConfigAsync(provider))
        {
            Assert.Equal(0, await config.AuditOutbox.CountAsync());
        }
        var cleared = state.Snapshot();
        Assert.Equal(0, cleared.PendingCount);
        Assert.Equal(0, cleared.OldestPendingTs);
    }

    [Fact]
    public async Task DrainDeliversHundredNormalRecordsWithoutQuarantine()
    {
        using var root = new TempRoot();
        await using var provider = Build(root.Path("scada.db"), root.Path("runtime.db"), migrateRuntime: true);
        var rows = Enumerable.Range(0, 100)
            .Select(i => (Id: (long)(1001 + i), Payload: Payload($"测试：正常记录 {i}")))
            .ToArray();
        await InsertOutboxBatchAsync(provider, rows);

        var drainer = provider.GetRequiredService<AuditOutboxDrainer>();
        Assert.True(await drainer.DrainAsync(200, 5, CancellationToken.None));

        await using var runtime = await RuntimeAsync(provider);
        Assert.Equal(100, await runtime.OperationLogs.CountAsync());
        Assert.Equal(100, await runtime.OperationLogs.Select(x => x.SourceId).Distinct().CountAsync());
        await using var config = await ConfigAsync(provider);
        Assert.Equal(0, await config.AuditOutbox.CountAsync());
        Assert.Equal(0, await config.AuditDeadLetters.CountAsync());
        var snapshot = provider.GetRequiredService<AuditOutboxHealthState>().Snapshot();
        Assert.Equal(0, snapshot.DeadLetterCount);
        Assert.Equal(0, snapshot.PendingCount);
    }

    [Fact]
    public async Task MixedBatchDeliversValidRecordsAndQuarantinesTheCorruptOne()
    {
        using var root = new TempRoot();
        await using var provider = Build(root.Path("scada.db"), root.Path("runtime.db"), migrateRuntime: true);
        var rows = Enumerable.Range(0, 99)
            .Select(i => (Id: (long)(2001 + i), Payload: Payload($"测试：正常记录 {i}")))
            .Append((Id: 2100L, Payload: "{ this is not valid json"))
            .ToArray();
        await InsertOutboxBatchAsync(provider, rows);

        var drainer = provider.GetRequiredService<AuditOutboxDrainer>();
        Assert.True(await drainer.DrainAsync(200, 5, CancellationToken.None));

        await using var runtime = await RuntimeAsync(provider);
        Assert.Equal(99, await runtime.OperationLogs.CountAsync());
        Assert.DoesNotContain(await runtime.OperationLogs.Select(x => x.SourceId).ToListAsync(), id => id == 2100);

        await using var config = await ConfigAsync(provider);
        Assert.Equal(0, await config.AuditOutbox.CountAsync());
        var letter = await config.AuditDeadLetters.AsNoTracking().SingleAsync();
        Assert.Equal(2100, letter.SourceId);
        // 原始损坏载荷必须原样保留，供管理员修复与追溯。
        Assert.Equal("{ this is not valid json", letter.Payload);
        Assert.False(string.IsNullOrWhiteSpace(letter.ErrorMessage));
        Assert.True(letter.FailedTs > 0);
        Assert.Equal(0, letter.RetryCount);
        Assert.False(letter.Resolved);
        Assert.Null(letter.ResolvedTs);

        var snapshot = provider.GetRequiredService<AuditOutboxHealthState>().Snapshot();
        Assert.Equal(1, snapshot.DeadLetterCount);
        Assert.Equal(letter.FailedTs, snapshot.OldestDeadLetterTs);
        Assert.Equal(0, snapshot.ConsecutiveFailures);
    }

    [Fact]
    public async Task AllCorruptBatchQuarantinesEveryRecordAndBackgroundKeepsRunning()
    {
        using var root = new TempRoot();
        await using var provider = Build(root.Path("scada.db"), root.Path("runtime.db"), migrateRuntime: true);
        var corrupt = Enumerable.Range(0, 100)
            .Select(i => (Id: (long)(3001 + i), Payload: i % 2 == 0 ? "{ broken" : "null"))
            .ToArray();
        await InsertOutboxBatchAsync(provider, corrupt);

        var drainer = provider.GetRequiredService<AuditOutboxDrainer>();
        var state = provider.GetRequiredService<AuditOutboxHealthState>();
        // 全批损坏也必须成功收口为“已隔离”，不能抛异常或把后台任务卡死。
        Assert.True(await drainer.DrainAsync(200, 5, CancellationToken.None));

        await using (var config = await ConfigAsync(provider))
        {
            Assert.Equal(0, await config.AuditOutbox.CountAsync());
            var letters = await config.AuditDeadLetters.AsNoTracking().OrderBy(x => x.SourceId).ToListAsync();
            Assert.Equal(100, letters.Count);
            Assert.Equal(corrupt.Select(x => x.Id), letters.Select(x => x.SourceId));
            Assert.All(letters, x =>
            {
                Assert.False(x.Resolved);
                Assert.True(x.FailedTs > 0);
                Assert.False(string.IsNullOrWhiteSpace(x.ErrorMessage));
            });
        }
        await using (var runtime = await RuntimeAsync(provider))
        {
            Assert.Equal(0, await runtime.OperationLogs.CountAsync());
        }
        Assert.Equal(100, state.Snapshot().DeadLetterCount);

        // 后台下一轮仍能正常处理新来的有效记录。
        await InsertOutboxAsync(provider, 3101, Payload("测试：隔离后继续投递"));
        Assert.True(await drainer.DrainAsync(200, 5, CancellationToken.None));
        await using (var runtime = await RuntimeAsync(provider))
        {
            Assert.Equal(1, await runtime.OperationLogs.CountAsync(x => x.Action == "测试：隔离后继续投递"));
        }
        Assert.Equal(100, state.Snapshot().DeadLetterCount);
        Assert.Equal(0, state.Snapshot().PendingCount);
    }

    [Fact]
    public async Task QuarantineWriteFailureKeepsOriginalOutboxRowsForRetry()
    {
        using var root = new TempRoot();
        await using var provider = Build(root.Path("scada.db"), root.Path("runtime.db"), migrateRuntime: true);
        await InsertOutboxBatchAsync(provider,
            (4001, Payload("测试：隔离失败保留-1")),
            (4002, Payload("测试：隔离失败保留-2")),
            (4003, "{ broken payload"));
        await using (var config = await ConfigAsync(provider))
        {
            // 模拟隔离区写入失败（磁盘/约束/触发器）：隔离 INSERT 中止时，同一事务里的删行也必须回滚。
            await config.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER block_audit_dead_letter BEFORE INSERT ON AuditDeadLetter BEGIN SELECT RAISE(ABORT, 'quarantine blocked'); END;");
        }

        var drainer = provider.GetRequiredService<AuditOutboxDrainer>();
        var state = provider.GetRequiredService<AuditOutboxHealthState>();
        Assert.False(await drainer.DrainAsync(200, 5, CancellationToken.None));

        await using (var config = await ConfigAsync(provider))
        {
            // 三条原始发件箱记录一条都不能少，包括已经投递成功的有效记录（靠 SourceId 查重，重复投递安全）。
            Assert.Equal(3, await config.AuditOutbox.CountAsync());
            Assert.Equal(0, await config.AuditDeadLetters.CountAsync());
            await config.Database.ExecuteSqlRawAsync("DROP TRIGGER block_audit_dead_letter");
            await config.Database.ExecuteSqlRawAsync("UPDATE AuditOutbox SET NextAttemptTs = 0, Attempts = 0, LastError = NULL");
        }

        Assert.True(await drainer.DrainAsync(200, 5, CancellationToken.None));
        await using (var runtime = await RuntimeAsync(provider))
        {
            Assert.Equal(2, await runtime.OperationLogs.CountAsync());
            Assert.Equal(2, await runtime.OperationLogs.Select(x => x.Action).Distinct().CountAsync());
        }
        await using (var config = await ConfigAsync(provider))
        {
            Assert.Equal(0, await config.AuditOutbox.CountAsync());
            var letter = await config.AuditDeadLetters.AsNoTracking().SingleAsync();
            Assert.Equal(4003, letter.SourceId);
        }
        Assert.Equal(1, state.Snapshot().DeadLetterCount);
        Assert.Equal(0, state.Snapshot().ConsecutiveFailures);
    }

    [Fact]
    public async Task CrashAfterRuntimeWriteThenRestartDoesNotDuplicateOperationLogs()
    {
        using var root = new TempRoot();
        var configPath = root.Path("scada.db");
        var runtimePath = root.Path("runtime.db");
        await using (var first = Build(configPath, runtimePath, migrateRuntime: true))
        {
            await InsertOutboxBatchAsync(first,
                (5001, Payload("测试：重启补投-1")),
                (5002, Payload("测试：重启补投-2")),
                (5003, Payload("测试：重启补投-3")));
            // 模拟“运行库已写入 5002，但删发件箱行前进程退出”。
            await using var runtime = await RuntimeAsync(first);
            runtime.OperationLogs.Add(new OperationLog
            {
                UserName = "system", Ts = 1, Action = "测试：重启前已写入", Result = "成功",
                TargetType = "Device", TargetId = "9", SourceId = 5002
            });
            await runtime.SaveChangesAsync();
        }

        // 重启：新的进程/服务容器接管同一组数据库文件。
        await using var second = Build(configPath, runtimePath, migrateRuntime: true);
        var drainer = second.GetRequiredService<AuditOutboxDrainer>();
        Assert.True(await drainer.DrainAsync(200, 5, CancellationToken.None));

        await using var verifyRuntime = await RuntimeAsync(second);
        Assert.Equal(3, await verifyRuntime.OperationLogs.CountAsync());
        var sourceIds = await verifyRuntime.OperationLogs.Select(x => x.SourceId).OrderBy(x => x).ToListAsync();
        Assert.Equal(new long?[] { 5001, 5002, 5003 }, sourceIds);
        await using var verifyConfig = await ConfigAsync(second);
        Assert.Equal(0, await verifyConfig.AuditOutbox.CountAsync());
        Assert.Equal(0, await verifyConfig.AuditDeadLetters.CountAsync());
    }

    [Fact]
    public async Task RepairedDeadLetterReplayWritesExactlyOneLogPerRecord()
    {
        using var root = new TempRoot();
        await using var provider = Build(root.Path("scada.db"), root.Path("runtime.db"), migrateRuntime: true);
        await InsertOutboxBatchAsync(provider,
            (6001, "{ broken one"),
            (6002, "{ broken two"));
        var drainer = provider.GetRequiredService<AuditOutboxDrainer>();
        Assert.True(await drainer.DrainAsync(200, 5, CancellationToken.None));

        var service = provider.GetRequiredService<AuditDeadLetterService>();
        List<AuditDeadLetter> letters;
        await using (var config = await ConfigAsync(provider))
        {
            letters = await config.AuditDeadLetters.AsNoTracking().OrderBy(x => x.SourceId).ToListAsync();
        }
        Assert.Equal(2, letters.Count);

        var firstPayload = Payload("测试：修复后重放-1");
        Assert.Equal(AuditDeadLetterReplayOutcome.Replayed,
            (await service.ReplayAsync(letters[0].Id, firstPayload, CancellationToken.None)).Outcome);
        // 重复点击重放：已处理，不再生成第二条日志。
        Assert.Equal(AuditDeadLetterReplayOutcome.AlreadyResolved,
            (await service.ReplayAsync(letters[0].Id, firstPayload, CancellationToken.None)).Outcome);

        var secondPayload = Payload("测试：修复后重放-2");
        Assert.Equal(AuditDeadLetterReplayOutcome.Replayed,
            (await service.ReplayAsync(letters[1].Id, secondPayload, CancellationToken.None)).Outcome);
        // 模拟“日志已写入运行库，但标记隔离记录已处理前进程退出”：把处理标记改回未处理后再重放一次。
        // 运行库已有同 SourceId 的日志，不得再写第二条，但要把隔离记录重新标记为已处理。
        await using (var config = await ConfigAsync(provider))
        {
            await config.Database.ExecuteSqlRawAsync(
                "UPDATE AuditDeadLetter SET Resolved = 0, ResolvedTs = NULL WHERE SourceId = 6002");
        }
        Assert.Equal(AuditDeadLetterReplayOutcome.Replayed,
            (await service.ReplayAsync(letters[1].Id, secondPayload, CancellationToken.None)).Outcome);
        Assert.Equal(AuditDeadLetterReplayOutcome.AlreadyResolved,
            (await service.ReplayAsync(letters[1].Id, secondPayload, CancellationToken.None)).Outcome);

        await using (var runtime = await RuntimeAsync(provider))
        {
            Assert.Equal(2, await runtime.OperationLogs.CountAsync());
            var bySource = await runtime.OperationLogs.AsNoTracking().OrderBy(x => x.SourceId).ToListAsync();
            Assert.Equal(new long?[] { 6001, 6002 }, bySource.Select(x => x.SourceId));
            Assert.Equal("测试：修复后重放-1", bySource[0].Action);
            Assert.Equal("测试：修复后重放-2", bySource[1].Action);
        }
        await using (var config = await ConfigAsync(provider))
        {
            var resolved = await config.AuditDeadLetters.AsNoTracking().OrderBy(x => x.SourceId).ToListAsync();
            Assert.All(resolved, x =>
            {
                Assert.True(x.Resolved);
                Assert.True(x.ResolvedTs > 0);
                Assert.True(x.RetryCount >= 1);
            });
            // 原始损坏载荷保留原文，不被修复载荷覆盖。
            Assert.Equal("{ broken one", resolved[0].Payload);
            Assert.Equal("{ broken two", resolved[1].Payload);
        }
        Assert.Equal(0, provider.GetRequiredService<AuditOutboxHealthState>().Snapshot().DeadLetterCount);
    }

    [Fact]
    public async Task ReplayRejectsUnparseablePayloadAndKeepsTheLetterUnresolved()
    {
        using var root = new TempRoot();
        await using var provider = Build(root.Path("scada.db"), root.Path("runtime.db"), migrateRuntime: true);
        await InsertOutboxAsync(provider, 6100, "{ broken");
        Assert.True(await provider.GetRequiredService<AuditOutboxDrainer>().DrainAsync(50, 5, CancellationToken.None));

        var service = provider.GetRequiredService<AuditDeadLetterService>();
        AuditDeadLetter letter;
        await using (var config = await ConfigAsync(provider))
        {
            letter = await config.AuditDeadLetters.AsNoTracking().SingleAsync();
        }

        var invalid = await service.ReplayAsync(letter.Id, "{ still broken", CancellationToken.None);
        Assert.Equal(AuditDeadLetterReplayOutcome.InvalidPayload, invalid.Outcome);
        Assert.False(string.IsNullOrWhiteSpace(invalid.Error));
        Assert.Equal(AuditDeadLetterReplayOutcome.NotFound,
            (await service.ReplayAsync(999_999, Payload("测试：不存在"), CancellationToken.None)).Outcome);

        await using (var config = await ConfigAsync(provider))
        {
            var still = await config.AuditDeadLetters.AsNoTracking().SingleAsync();
            Assert.False(still.Resolved);
            Assert.Null(still.ResolvedTs);
            Assert.Equal(1, still.RetryCount);
            Assert.Equal("{ broken", still.Payload);
        }
        await using (var runtime = await RuntimeAsync(provider))
        {
            Assert.Equal(0, await runtime.OperationLogs.CountAsync());
        }
        Assert.Equal(1, provider.GetRequiredService<AuditOutboxHealthState>().Snapshot().DeadLetterCount);
    }

    [Fact]
    public async Task InlineDeliverySkipsCorruptRowsAndLeavesQuarantineToBackground()
    {
        using var root = new TempRoot();
        await using var provider = Build(root.Path("scada.db"), root.Path("runtime.db"), migrateRuntime: true);
        await InsertOutboxBatchAsync(provider,
            (7001, Payload("测试：内联正常记录")),
            (7002, "{ broken inline"));

        var drainer = provider.GetRequiredService<AuditOutboxDrainer>();
        // 内联路径只投不删、不写配置库：不能因为一条坏载荷丢掉同批有效记录，也不能在此时删原行。
        Assert.True(await drainer.TryDrainAsync(200, 5, CancellationToken.None));
        await using (var runtime = await RuntimeAsync(provider))
        {
            Assert.Equal(1, await runtime.OperationLogs.CountAsync(x => x.Action == "测试：内联正常记录"));
        }
        await using (var config = await ConfigAsync(provider))
        {
            Assert.Equal(2, await config.AuditOutbox.CountAsync());
            Assert.Equal(0, await config.AuditDeadLetters.CountAsync());
        }

        Assert.True(await drainer.DrainAsync(200, 5, CancellationToken.None));
        await using (var runtime = await RuntimeAsync(provider))
        {
            Assert.Equal(1, await runtime.OperationLogs.CountAsync());
        }
        await using (var config = await ConfigAsync(provider))
        {
            Assert.Equal(0, await config.AuditOutbox.CountAsync());
            var letter = await config.AuditDeadLetters.AsNoTracking().SingleAsync();
            Assert.Equal(7002, letter.SourceId);
        }
    }

    private static string Payload(string action) => System.Text.Json.JsonSerializer.Serialize(new OperationLog
    {
        UserName = "system", Ts = 1, Action = action, Result = "成功", TargetType = "Device", TargetId = "1"
    });

    private static async Task InsertOutboxAsync(IServiceProvider provider, long id, string payload)
    {
        await using var config = await ConfigAsync(provider);
        await config.Database.ExecuteSqlAsync(
            $"INSERT INTO AuditOutbox (Id, CreatedTs, Payload, Attempts, NextAttemptTs) VALUES ({id}, 0, {payload}, 0, 0)");
    }

    private static async Task InsertOutboxBatchAsync(IServiceProvider provider, params (long Id, string Payload)[] rows)
    {
        await using var config = await ConfigAsync(provider);
        foreach (var (id, payload) in rows)
        {
            await config.Database.ExecuteSqlAsync(
                $"INSERT INTO AuditOutbox (Id, CreatedTs, Payload, Attempts, NextAttemptTs) VALUES ({id}, 0, {payload}, 0, 0)");
        }
    }

    private static ServiceProvider Build(string configPath, string runtimePath, bool migrateRuntime)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContextFactory<ConfigDbContext>((sp, options) => options
            .UseSqlite($"Data Source={configPath};Pooling=False")
            .AddInterceptors(new SqlitePragmaInterceptor(fullDurability: true), new AuditInterceptor(sp)));
        services.AddDbContextFactory<RuntimeDbContext>(options => options
            .UseSqlite($"Data Source={runtimePath};Pooling=False")
            .AddInterceptors(new SqlitePragmaInterceptor(fullDurability: true)));
        services.AddSingleton<AuditOutboxHealthState>();
        services.AddSingleton<AuditOutboxDrainer>();
        services.AddSingleton<AuditDeadLetterService>();
        var provider = services.BuildServiceProvider();

        using (var config = provider.GetRequiredService<IDbContextFactory<ConfigDbContext>>().CreateDbContext())
            config.Database.Migrate();
        if (migrateRuntime)
        {
            using var runtime = provider.GetRequiredService<IDbContextFactory<RuntimeDbContext>>().CreateDbContext();
            runtime.Database.Migrate();
        }
        return provider;
    }

    private static async Task<int> CreateDeviceAsync(IServiceProvider provider, string name)
    {
        await using var config = await ConfigAsync(provider);
        var device = new Device { Name = name, Protocol = ProtocolType.ModbusTcp, Host = "127.0.0.1" };
        config.Devices.Add(device);
        await config.SaveChangesAsync();
        return device.Id;
    }

    private static Task<ConfigDbContext> ConfigAsync(IServiceProvider provider) =>
        provider.GetRequiredService<IDbContextFactory<ConfigDbContext>>().CreateDbContextAsync();

    private static Task<RuntimeDbContext> RuntimeAsync(IServiceProvider provider) =>
        provider.GetRequiredService<IDbContextFactory<RuntimeDbContext>>().CreateDbContextAsync();
}
