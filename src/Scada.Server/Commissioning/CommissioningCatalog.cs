namespace Scada.Server.Commissioning;

/// <summary>导入模板目录：给前端“下载模板/查看示例”用，字段名与解析器的别名表保持一致。</summary>
public static class CommissioningCatalog
{
    public static CommissioningTemplatesView Templates() => new()
    {
        Templates =
        [
            new CommissioningTemplateColumn
            {
                Kind = CommissioningImportKinds.Io,
                Name = "IO 清单",
                Description = "每行一个 IO 点位：编号、名称、方向（DI/DO/AI/AO）、地址、所在设备与工站；可用测点名称或测点ID 绑定已有测点。",
                Header = "点位编号,名称,方向,地址,设备,工站,测点名称,单位,预期",
                SampleRow = "DI01,上料位光电,DI,I0.0,1号机,上料工站,上料位光电,,有料时 ON",
                Fields =
                [
                    new CommissioningTemplateField { Name = "点位编号", Label = "点位编号", Required = true, Example = "DI01" },
                    new CommissioningTemplateField { Name = "名称", Label = "名称", Required = true, Example = "上料位光电" },
                    new CommissioningTemplateField { Name = "方向", Label = "方向", Required = false, Example = "DI" },
                    new CommissioningTemplateField { Name = "地址", Label = "地址", Required = false, Example = "I0.0" },
                    new CommissioningTemplateField { Name = "设备", Label = "设备", Required = false, Example = "1号机" },
                    new CommissioningTemplateField { Name = "工站", Label = "工站", Required = false, Example = "上料工站" },
                    new CommissioningTemplateField { Name = "测点名称", Label = "绑定测点名称（或使用 测点ID 列）", Required = false, Example = "上料位光电" },
                    new CommissioningTemplateField { Name = "单位", Label = "单位", Required = false, Example = "" },
                    new CommissioningTemplateField { Name = "预期", Label = "预期行为/备注", Required = false, Example = "有料时 ON" }
                ]
            },
            new CommissioningTemplateColumn
            {
                Kind = CommissioningImportKinds.Plc,
                Name = "PLC 变量表",
                Description = "每行一个 PLC 变量：变量名、地址、数据类型、注释；自动识别 Bool/String 与模拟量并纳入 IO 检查。",
                Header = "变量名,地址,数据类型,注释,设备,工站,测点名称,单位",
                SampleRow = "DB1.DBX0.0,DB1.DBX0.0,Bool,夹爪到位,1号机,装配工站,夹爪到位,",
                Fields =
                [
                    new CommissioningTemplateField { Name = "变量名", Label = "变量名", Required = true, Example = "DB1.DBX0.0" },
                    new CommissioningTemplateField { Name = "地址", Label = "地址", Required = false, Example = "DB1.DBX0.0" },
                    new CommissioningTemplateField { Name = "数据类型", Label = "数据类型", Required = false, Example = "Bool" },
                    new CommissioningTemplateField { Name = "注释", Label = "注释", Required = false, Example = "夹爪到位" },
                    new CommissioningTemplateField { Name = "设备", Label = "设备", Required = false, Example = "1号机" },
                    new CommissioningTemplateField { Name = "工站", Label = "工站", Required = false, Example = "装配工站" },
                    new CommissioningTemplateField { Name = "测点名称", Label = "绑定测点名称（或使用 测点ID 列）", Required = false, Example = "夹爪到位" },
                    new CommissioningTemplateField { Name = "单位", Label = "单位", Required = false, Example = "" }
                ]
            },
            new CommissioningTemplateColumn
            {
                Kind = CommissioningImportKinds.Actions,
                Name = "动作清单",
                Description = "每行一个动作：类型支持 气缸/伺服/机器人/真空/通用；信号列填已有测点名称或测点ID；节拍要求(ms) 为动作标准耗时，超时(ms) 为允许动作超时。",
                Header = "动作编号,动作名称,类型,工站,顺序,开始信号,到位信号,到位信号2,目标位置信号,实际位置信号,忙碌信号,异常信号,真空压力信号,超时(ms),节拍要求(ms),允许偏差,目标位置值,压力下限,压力上限,压力波动上限,建立时间上限(ms)",
                SampleRow = "A01,夹爪夹紧,气缸,装配工站,1,夹爪夹紧命令,夹爪夹紧到位,夹爪松开到位,,,,,,1500,1200,,,,,,",
                Fields =
                [
                    new CommissioningTemplateField { Name = "动作编号", Label = "动作编号", Required = true, Example = "A01" },
                    new CommissioningTemplateField { Name = "动作名称", Label = "动作名称", Required = true, Example = "夹爪夹紧" },
                    new CommissioningTemplateField { Name = "类型", Label = "动作类型（气缸/伺服/机器人/真空/通用）", Required = true, Example = "气缸" },
                    new CommissioningTemplateField { Name = "工站", Label = "工站", Required = false, Example = "装配工站" },
                    new CommissioningTemplateField { Name = "顺序", Label = "工序顺序（大于 0 参与工序检查）", Required = false, Example = "1" },
                    new CommissioningTemplateField { Name = "开始信号", Label = "开始/启动信号", Required = false, Example = "夹爪夹紧命令" },
                    new CommissioningTemplateField { Name = "到位信号", Label = "到位/完成信号", Required = false, Example = "夹爪夹紧到位" },
                    new CommissioningTemplateField { Name = "到位信号2", Label = "第二到位信号（气缸缩回到位）", Required = false, Example = "夹爪松开到位" },
                    new CommissioningTemplateField { Name = "目标位置信号", Label = "伺服目标位置信号", Required = false, Example = "" },
                    new CommissioningTemplateField { Name = "实际位置信号", Label = "伺服实际位置信号", Required = false, Example = "" },
                    new CommissioningTemplateField { Name = "忙碌信号", Label = "机器人忙碌信号", Required = false, Example = "" },
                    new CommissioningTemplateField { Name = "异常信号", Label = "机器人异常/故障信号", Required = false, Example = "" },
                    new CommissioningTemplateField { Name = "真空压力信号", Label = "真空压力/真空度信号", Required = false, Example = "" },
                    new CommissioningTemplateField { Name = "超时(ms)", Label = "动作超时（毫秒）", Required = false, Example = "1500" },
                    new CommissioningTemplateField { Name = "节拍要求(ms)", Label = "动作节拍要求（毫秒）", Required = false, Example = "1200" },
                    new CommissioningTemplateField { Name = "允许偏差", Label = "伺服到位允许偏差", Required = false, Example = "0.5" },
                    new CommissioningTemplateField { Name = "目标位置值", Label = "固定目标位置值（无目标位置信号时使用）", Required = false, Example = "" },
                    new CommissioningTemplateField { Name = "压力下限", Label = "真空压力稳定范围下限", Required = false, Example = "" },
                    new CommissioningTemplateField { Name = "压力上限", Label = "真空压力达标上限（小于等于视为建立）", Required = false, Example = "-60" },
                    new CommissioningTemplateField { Name = "压力波动上限", Label = "保压期间允许的压力波动带宽", Required = false, Example = "10" },
                    new CommissioningTemplateField { Name = "建立时间上限(ms)", Label = "真空建立时间上限（毫秒）", Required = false, Example = "2000" }
                ]
            },
            new CommissioningTemplateColumn
            {
                Kind = CommissioningImportKinds.Takt,
                Name = "设备节拍要求",
                Description = "每个工站一行：节拍要求(ms) 或 节拍要求(秒)、最大等待(ms)。与动作清单中的工站名对应。",
                Header = "工站,节拍要求(ms),最大等待(ms),备注",
                SampleRow = "装配工站,3000,800,含上下料",
                Fields =
                [
                    new CommissioningTemplateField { Name = "工站", Label = "工站", Required = true, Example = "装配工站" },
                    new CommissioningTemplateField { Name = "节拍要求(ms)", Label = "节拍要求（毫秒）", Required = false, Example = "3000" },
                    new CommissioningTemplateField { Name = "最大等待(ms)", Label = "动作间最大等待（毫秒）", Required = false, Example = "800" },
                    new CommissioningTemplateField { Name = "备注", Label = "备注", Required = false, Example = "含上下料" }
                ]
            }
        ]
    };
}