using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Protocols;

namespace Scada.Collector;

/// <summary>
/// 读取计划构建：把同一轮采集的测点按区域/地址合并成读块。
/// 只有驱动能力声明了 SupportsBatchRead 的协议（当前为 Modbus 家族与 SiemensS7）才启用「带浪费预算的近邻合并」：
/// 在原有 10 个单位空洞容忍度之上，允许桥接稍大的空洞，但前提是合并后多读的地址不超过读块长度的 25%，
/// 且不超过 64 个单位——用少量多余寄存器换取少一次往返事务，避免为了省几个寄存器把 100ms 档位拆成多次请求。
/// 不支持批量读取的协议（OPC UA/文本地址协议或逐点读取的驱动）保持原有计划与逐点读取逻辑，不做跨空洞合并。
/// </summary>
public sealed class ReadPlanBuilder : IReadPlanBuilder
{
    private const int MaxGap = 10;
    private const int AdaptiveMaxGap = 64;
    private const int S7AdaptiveMaxGap = 8;
    private const double AdaptiveWasteRatio = 0.25;
    private const int MaxRegisterLength = 125;
    private const int MaxBitLength = 2000;

    public ReadPlan Build(Device device, IReadOnlyList<Tag> tags)
    {
        if (device.Protocol == ProtocolType.OpcUa || ProtocolCatalog.IsTextAddress(device.Protocol)) return new ReadPlan { DeviceId = device.Id, Tags = tags };
        var capabilities = DriverCapabilityCatalog.For(device.Protocol);
        if (device.Protocol == ProtocolType.SiemensS7) return BuildS7(device, tags, capabilities.SupportsBatchRead);
        var maxRegisters = capabilities.MaxReadRegisters > 0 ? capabilities.MaxReadRegisters : MaxRegisterLength;
        var maxBits = capabilities.MaxReadBits > 0 ? capabilities.MaxReadBits : MaxBitLength;
        var blocks = BuildBlocks(device, tags, maxRegisters, maxBits, capabilities.SupportsBatchRead);
        return new ReadPlan
        {
            DeviceId = device.Id,
            Blocks = blocks,
            Tags = tags
        };
    }

    private static List<ReadBlock> BuildBlocks(Device device, IReadOnlyList<Tag> tags, int maxRegisters, int maxBits, bool adaptive)
    {
        var blocks = new List<ReadBlock>();

        foreach (var areaGroup in tags.GroupBy(x => x.Area).OrderBy(x => x.Key))
        {
            var maxLength = areaGroup.Key is TagArea.Coil or TagArea.DiscreteInput ? maxBits : maxRegisters;
            var ordered = areaGroup.OrderBy(x => x.Address).ThenBy(x => x.Id).ToList();

            var pending = new List<Tag>();
            var blockStart = 0;
            var blockEnd = 0;

            void Flush()
            {
                if (pending.Count == 0)
                {
                    return;
                }

                blocks.Add(new ReadBlock
                {
                    Area = areaGroup.Key,
                    StartAddress = blockStart,
                    Length = blockEnd - blockStart + 1,
                    Tags = pending.Select(tag => new TagReadItem(
                        tag.Id,
                        tag.Address - blockStart,
                        tag.DataType,
                        device.ByteOrder,
                        TextLength: tag.DataType == TagDataType.String ? tag.TextLength : 0)).ToList()
                });
                pending.Clear();
            }

            foreach (var tag in ordered)
            {
                var tagEnd = tag.Address + (areaGroup.Key is TagArea.Coil or TagArea.DiscreteInput ? 1 : PointAddress.RegisterCount(tag)) - 1;

                if (pending.Count == 0)
                {
                    blockStart = tag.Address;
                    blockEnd = tagEnd;
                    pending.Add(tag);
                    continue;
                }

                var gap = tag.Address - blockEnd - 1;
                var newLength = Math.Max(blockEnd, tagEnd) - blockStart + 1;
                var allowedGap = adaptive
                    ? Math.Max(MaxGap, Math.Min(AdaptiveMaxGap, (int)(newLength * AdaptiveWasteRatio)))
                    : MaxGap;
                if (gap <= allowedGap && newLength <= maxLength)
                {
                    pending.Add(tag);
                    blockEnd = Math.Max(blockEnd, tagEnd);
                }
                else
                {
                    Flush();
                    blockStart = tag.Address;
                    blockEnd = tagEnd;
                    pending.Add(tag);
                }
            }

            Flush();
        }

        return blocks;
    }

    private static ReadPlan BuildS7(Device device, IReadOnlyList<Tag> tags, bool adaptive)
    {
        var declaredBytes = DriverCapabilityCatalog.For(ProtocolType.SiemensS7).MaxReadBytes;
        var maxBytes = declaredBytes > 0 ? declaredBytes : 200;
        var blocks = new List<ReadBlock>();
        foreach (var group in tags.GroupBy(x => (x.Area, Db: x.Area == TagArea.DataBlock ? x.DbNumber : 1)))
        {
            var pending = new List<Tag>();
            var start = 0; var end = 0;
            void Flush()
            {
                if (pending.Count == 0) return;
                blocks.Add(new ReadBlock { Area = group.Key.Area, DbNumber = group.Key.Db, StartAddress = start, Length = end - start,
                    Tags = pending.Select(x => new TagReadItem(x.Id, x.Address - start, x.DataType, ByteOrder.ABCD, x.BitOffset, x.DataType == TagDataType.String ? x.TextLength : 0)).ToList() });
                pending.Clear();
            }
            foreach (var tag in group.OrderBy(x => x.Address).ThenBy(x => x.Id))
            {
                var tagEnd = tag.Address + PointAddress.ByteCount(tag);
                if (pending.Count > 0)
                {
                    var gap = tag.Address - end;
                    var mergedEnd = Math.Max(end, tagEnd);
                    var mergedLength = mergedEnd - start;
                    var allowedGap = adaptive ? Math.Max(0, Math.Min(S7AdaptiveMaxGap, (int)(mergedLength * AdaptiveWasteRatio))) : 0;
                    if (gap > allowedGap || mergedLength > maxBytes) Flush();
                }
                if (pending.Count == 0) { start = tag.Address; end = tag.Address; }
                pending.Add(tag); end = Math.Max(end, tagEnd);
            }
            Flush();
        }
        return new ReadPlan { DeviceId = device.Id, Tags = tags, Blocks = blocks };
    }
}