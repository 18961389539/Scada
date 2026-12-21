using Scada.Core.Entities;
using Scada.Core.Enums;

namespace Scada.Core.Models;

public static class ObjectTemplateExamples
{
    public static ObjectTemplateDocument Pump()
    {
        ScreenNode Node(string id, string type, string text, int x, int y, int w = 160, int h = 100) => new()
        { Id = id, Type = type, Text = text, X = x, Y = y, Width = w, Height = h };
        var start = Node("start", "button", "启动", 90, 300, 150, 48);
        start.Action = new() { Type = "command", Value = 1 };
        var stop = Node("stop", "button", "停止", 270, 300, 150, 48);
        stop.Action = new() { Type = "command", Value = 0 };
        return new()
        {
            Tags =
            [
                new() { Key = "run", AddressOffset = 0, Properties = new Tag { DeviceId = 1, Name = "运行", Area = TagArea.Coil, DataType = TagDataType.Bool, Writable = true, MinValue = 0, MaxValue = 1 } },
                new() { Key = "frequency", AddressOffset = 0, Properties = new Tag { DeviceId = 1, Name = "频率", Area = TagArea.HoldingRegister, DataType = TagDataType.Float, Writable = true, Unit = "Hz", MinValue = 0, MaxValue = 50, Deadband = .1 } },
                new() { Key = "fault", AddressOffset = 2, Properties = new Tag { DeviceId = 1, Name = "故障代码", Area = TagArea.HoldingRegister, DataType = TagDataType.UInt16, MinValue = 0, MaxValue = 65535 } }
            ],
            Alarms = [new() { Key = "fault", TagKey = "fault", Properties = new AlarmRule { TagId = 1, Type = AlarmRuleType.High, Threshold = 0, Level = AlarmLevel.Critical,
                Message = "{device} 故障代码非零，请按代码排查",
                Cause = "控制器报警位为 1：过载、缺相或安全回路断开", Action = "读取控制器故障代码，排除后复位并确认运行" } }],
            Panel = new ScreenDocument
            {
                Width = 800, Height = 480,
                Nodes = [Node("title", "text", "水泵操作面板", 50, 20, 700, 50), Node("pump", "pump", "运行状态", 90, 110, 200, 150),
                    Node("frequencyLabel", "text", "频率 / Hz", 400, 90, 250, 40), Node("frequency", "value", "频率", 400, 140, 250, 60),
                    Node("faultLabel", "text", "故障代码", 400, 220, 250, 40), Node("fault", "value", "故障代码", 400, 270, 250, 50), start, stop]
            },
            Bindings = new() { ["pump"] = "run", ["frequency"] = "frequency", ["fault"] = "fault" },
            ActionBindings = new() { ["start"] = "run", ["stop"] = "run" }
        };
    }

    /// <summary>
    /// 首个非标设备模板：由水泵模板的字段布局与面板写法复制而来，面向测试台工位。
    /// 七路信号全部落在保持寄存器，模板只保存默认值，现场报警阈值等修改保存在实例自己的规则上。
    /// </summary>
    public static ObjectTemplateDocument TestBench()
    {
        ScreenNode Node(string id, string type, string text, int x, int y, int w = 180, int h = 36) => new()
        { Id = id, Type = type, Text = text, X = x, Y = y, Width = w, Height = h };
        return new()
        {
            Tags =
            [
                new() { Key = "state", AddressOffset = 0, Direction = "read", Properties = new Tag { DeviceId = 1, Name = "设备状态", Area = TagArea.HoldingRegister, DataType = TagDataType.UInt16, MinValue = 0, MaxValue = 3, Description = "0=停止 1=运行 2=待机 3=故障" } },
                new() { Key = "cycleTime", AddressOffset = 1, Direction = "read", Properties = new Tag { DeviceId = 1, Name = "节拍", Area = TagArea.HoldingRegister, DataType = TagDataType.Float, Unit = "s", MinValue = 0, MaxValue = 600, Deadband = 0.1, Description = "单件测试周期" } },
                new() { Key = "vacuum", AddressOffset = 3, Direction = "read", Properties = new Tag { DeviceId = 1, Name = "真空度", Area = TagArea.HoldingRegister, DataType = TagDataType.Float, Unit = "kPa", MinValue = 0, MaxValue = 100, Deadband = 0.5, Description = "吸盘真空度，低于下限触发报警" } },
                new() { Key = "flow", AddressOffset = 5, Direction = "read", Properties = new Tag { DeviceId = 1, Name = "流量", Area = TagArea.HoldingRegister, DataType = TagDataType.Float, Unit = "L/min", MinValue = 0, MaxValue = 200, Deadband = 0.5, Description = "测试气路流量" } },
                new() { Key = "verdict", AddressOffset = 7, Direction = "read", Properties = new Tag { DeviceId = 1, Name = "判定", Area = TagArea.HoldingRegister, DataType = TagDataType.UInt16, MinValue = 0, MaxValue = 2, Description = "0=未判定 1=OK 2=NG" } },
                new() { Key = "faultCode", AddressOffset = 8, Direction = "read", Properties = new Tag { DeviceId = 1, Name = "故障码", Area = TagArea.HoldingRegister, DataType = TagDataType.UInt16, MinValue = 0, MaxValue = 65535, Description = "0 表示无故障" } },
                new() { Key = "serialNumber", AddressOffset = 9, Direction = "read", Properties = new Tag { DeviceId = 1, Name = "序列号", Area = TagArea.HoldingRegister, DataType = TagDataType.String, TextLength = 20, Description = "产品序列号 SN（ASCII，20 字节）" } }
            ],
            Alarms =
            [
                new() { Key = "fault", TagKey = "faultCode", Properties = new AlarmRule { TagId = 1, Type = AlarmRuleType.High, Threshold = 0, Level = AlarmLevel.Critical,
                    Message = "{device} 故障码非零，请按代码排查",
                    Cause = "测试台自检失败或安全回路断开", Action = "读取故障码，排除后复位并确认设备状态" } },
                new() { Key = "cycleHigh", TagKey = "cycleTime", Properties = new AlarmRule { TagId = 1, Type = AlarmRuleType.High, Threshold = 30, Level = AlarmLevel.Warning,
                    Message = "{device} 节拍超过 30 秒",
                    Cause = "工位卡滞、来料延迟或人工补料", Action = "检查夹具动作与来料供应后确认节拍" } },
                new() { Key = "vacuumLow", TagKey = "vacuum", Properties = new AlarmRule { TagId = 1, Type = AlarmRuleType.Low, Threshold = 60, Level = AlarmLevel.Warning,
                    Message = "{device} 真空度低于 60 kPa",
                    Cause = "真空泵未建立负压或吸盘管路泄漏", Action = "检查真空泵、吸盘与管路密封" } }
            ],
            Panel = new ScreenDocument
            {
                Width = 800, Height = 480,
                Nodes =
                [
                    Node("title", "text", "测试台设备面板", 50, 20, 700, 50),
                    Node("stateLabel", "text", "设备状态", 50, 90, 180, 32), Node("state", "value", "设备状态", 50, 128, 180, 48),
                    Node("cycleTimeLabel", "text", "节拍 / s", 270, 90, 180, 32), Node("cycleTime", "value", "节拍", 270, 128, 180, 48),
                    Node("vacuumLabel", "text", "真空度 / kPa", 490, 90, 180, 32), Node("vacuum", "value", "真空度", 490, 128, 180, 48),
                    Node("flowLabel", "text", "流量 / L/min", 50, 220, 180, 32), Node("flow", "value", "流量", 50, 258, 180, 48),
                    Node("verdictLabel", "text", "判定", 270, 220, 180, 32), Node("verdict", "value", "判定", 270, 258, 180, 48),
                    Node("faultLabel", "text", "故障码", 490, 220, 180, 32), Node("faultCode", "value", "故障码", 490, 258, 180, 48),
                    Node("serialLabel", "text", "序列号 SN", 50, 350, 400, 32), Node("serialNumber", "value", "序列号", 50, 388, 400, 48)
                ]
            },
            Bindings = new()
            {
                ["state"] = "state", ["cycleTime"] = "cycleTime", ["vacuum"] = "vacuum", ["flow"] = "flow",
                ["verdict"] = "verdict", ["faultCode"] = "faultCode", ["serialNumber"] = "serialNumber"
            },
            ActionBindings = new()
        };
    }
}
