namespace Scada.Server.Tests;

// 主备集成测试会在本机拉起两个独立服务进程，靠条件轮询等待选主/复制/接管完成。
// 全量并行时 CPU 与磁盘被其他用例占满，30 秒的等待窗口曾出现超时（单跑 1 分钟稳定通过）。
// 这里把 HA 集群用例隔离成一个不与其他 collection 并行的集合：只增加约一分钟总时长，
// 换掉随机红灯。新增同类「起真实进程 + 轮询等待」的用例也放进这个集合。
[CollectionDefinition("ha-cluster", DisableParallelization = true)]
public sealed class HaClusterCollection;
