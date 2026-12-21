using Xunit;

// 长时/故障注入用例会测量进程级 CPU 与内存，同一进程内并行会互相污染指标并放大计时抖动，
// 因此整个测试程序集顺序执行；每个用例自身仍然可以并发驱动被测组件。
[assembly: CollectionBehavior(DisableTestParallelization = true)]