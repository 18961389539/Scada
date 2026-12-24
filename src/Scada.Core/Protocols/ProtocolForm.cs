namespace Scada.Core.Protocols;

/// <summary>设备参数表单元数据：字段、默认端口与地址提示。前端按 LabelKey/HelpKey 本地化，字面量 Label 保持原样。</summary>
public sealed record ProtocolFormField(
    string Key,
    string Type,
    object Default,
    string? LabelKey = null,
    string? Label = null,
    IReadOnlyList<string>? Options = null,
    double? Min = null,
    double? Max = null,
    string? PlaceholderKey = null,
    string? Placeholder = null,
    string? HelpKey = null,
    string? Help = null,
    bool Locked = false,
    string? Capability = null);

public sealed record ProtocolFormSpec(
    int DefaultPort,
    IReadOnlyList<ProtocolFormField> Fields,
    string AddressPlaceholder,
    string? AddressPlaceholderKey = null,
    string? AddressHelpKey = null,
    string? NoticeKey = null,
    string? LabelKey = null,
    string? Label = null);

internal static class FormField
{
    public static ProtocolFormField Text(string key, string @default, string? labelKey = null, string? label = null,
        string? placeholderKey = null, string? placeholder = null, string? helpKey = null) =>
        new(key, "text", @default, LabelKey: labelKey, Label: label, PlaceholderKey: placeholderKey, Placeholder: placeholder, HelpKey: helpKey);

    public static ProtocolFormField Number(string key, int @default, string? labelKey = null, string? label = null,
        double? min = null, double? max = null, string? helpKey = null, string? capability = null) =>
        new(key, "number", @default, LabelKey: labelKey, Label: label, Min: min, Max: max, HelpKey: helpKey, Capability: capability);

    public static ProtocolFormField Select(string key, string @default, string[] options, string? labelKey = null, string? label = null, string? helpKey = null) =>
        new(key, "select", @default, LabelKey: labelKey, Label: label, Options: options, HelpKey: helpKey);

    public static ProtocolFormField Bool(string key, bool @default, string? labelKey = null, string? label = null, string? helpKey = null, bool locked = false, string? capability = null) =>
        new(key, "bool", @default, LabelKey: labelKey, Label: label, HelpKey: helpKey, Locked: locked, Capability: capability);
}

/// <summary>各 IProtocolSpec 表单定义。字段键与协议 Options 属性（camelCase）对齐。</summary>
public static class ProtocolForms
{
    public static ProtocolFormSpec Mqtt { get; } = new(
        DefaultPort: 1883,
        Fields:
        [
            FormField.Text("clientId", "", labelKey: "protocols.clientId", placeholderKey: "protocols.leaveEmptyAutoGenerateUnique"),
            FormField.Select("version", "V500", ["V500", "V311"], labelKey: "protocols.mqttVersion"),
            FormField.Bool("useTls", false, label: "TLS"),
            FormField.Bool("allowUntrustedCertificate", false, labelKey: "protocols.skipCertificateValidation", helpKey: "protocols.debuggingOnlyImportTrustedCa"),
            FormField.Bool("allowPlaintextPassword", false, labelKey: "protocols.allowPlaintextPassword", helpKey: "protocols.sendsPasswordWithoutTlsIsolated"),
            FormField.Number("keepAliveSec", 30, labelKey: "protocols.heartbeatS", min: 5, max: 3600),
            FormField.Number("qos", 1, label: "QoS", min: 0, max: 2),
            FormField.Bool("cleanSession", true, labelKey: "protocols.clearSession"),
            FormField.Bool("retainWrites", false, labelKey: "protocols.writeRetainedMessage"),
            FormField.Bool("confirmWrites", true, labelKey: "protocols.writeWaitsStatusReport", helpKey: "protocols.whenOffSuccessfulPublishCounts"),
            FormField.Number("staleAfterMs", 0, labelKey: "protocols.failureDetectionMs", min: 0, max: 86400000, helpKey: "protocols.qualityBecomesUncertainIfNo"),
        ],
        AddressPlaceholder: "plant/boiler|$.temp;w=plant/boiler/set;wpath=$.value;ts=$.ts",
        AddressHelpKey: "protocols.stateTopicJsonPathW",
        LabelKey: "protocols.mqttJsonTopicMapping");

    public static ProtocolFormSpec SparkplugB { get; } = new(
        DefaultPort: 1883,
        Fields:
        [
            FormField.Text("groupId", "", label: "Group ID"),
            FormField.Text("edgeNodeId", "", label: "Edge Node ID"),
            FormField.Text("deviceId", "", label: "Device ID", placeholderKey: "protocols.leaveEmptyNodeLevelMetric"),
            FormField.Text("primaryHostId", "", label: "Primary Host ID", helpKey: "protocols.whenSetPublishStateSet"),
            FormField.Bool("requestRebirth", true, labelKey: "protocols.requestRebirthAutomatically"),
            FormField.Bool("confirmWrites", true, labelKey: "protocols.writeWaitsDataReport"),
            FormField.Text("clientId", "", labelKey: "protocols.clientId", placeholderKey: "protocols.leaveEmptyAutoGenerateUnique"),
            FormField.Select("version", "V500", ["V500", "V311"], labelKey: "protocols.mqttVersion"),
            FormField.Bool("useTls", false, label: "TLS"),
            FormField.Bool("allowUntrustedCertificate", false, labelKey: "protocols.skipCertificateValidation", helpKey: "protocols.debuggingOnlyImportTrustedCa"),
            FormField.Bool("allowPlaintextPassword", false, labelKey: "protocols.allowPlaintextPassword", helpKey: "protocols.sendsPasswordWithoutTlsIsolated"),
            FormField.Number("keepAliveSec", 30, labelKey: "protocols.heartbeatS", min: 5, max: 3600),
        ],
        AddressPlaceholder: "Inputs/Temperature",
        AddressHelpKey: "protocols.metricNameMustAppearNbirth",
        Label: "MQTT Sparkplug B");

    public static ProtocolFormSpec MitsubishiMc { get; } = new(
        DefaultPort: 5000,
        Fields:
        [
            FormField.Select("engine", "Native", ["Native", "IotClient"], labelKey: "protocols.transportEngine", helpKey: "protocols.iotclientEngineSupportsTcpBinary"),
            FormField.Select("format", "Binary", ["Binary", "Ascii"], labelKey: "protocols.messageFormat"),
            FormField.Select("transport", "Tcp", ["Tcp", "Udp"], labelKey: "protocols.transport"),
            FormField.Number("networkNo", 0, labelKey: "protocols.networkNumber", min: 0, max: 255),
            FormField.Number("pcNo", 255, labelKey: "protocols.pcNumber", min: 0, max: 255),
            FormField.Number("moduleIo", 1023, labelKey: "protocols.requestTargetModuleIo", min: 0, max: 65535, helpKey: "protocols.default0x03ffLocalCpu"),
            FormField.Number("moduleStation", 0, labelKey: "protocols.requestTargetStationNumber", min: 0, max: 255),
            FormField.Number("monitoringTimer", 8, labelKey: "protocols.watchdogTimer250Ms", min: 0, max: 65535),
            FormField.Bool("highWordFirst", false, labelKey: "protocols.text32BitHighWordFirst", helpKey: "protocols.mitsubishiDefaultsLowWordFirst"),
            FormField.Number("maxGap", 16, labelKey: "protocols.batchReadGapMerge", min: 0, max: 256),
        ],
        AddressPlaceholder: "D100、D100.3、M10、X1F、W1A0、ZR1000",
        AddressHelpKey: "protocols.deviceNumberXYB",
        NoticeKey: "protocols.plcMustOpenMcProtocol",
        LabelKey: "protocols.mitsubishiMc3eFrame");

    public static ProtocolFormSpec OmronFins { get; } = new(
        DefaultPort: 9600,
        Fields:
        [
            FormField.Select("transport", "Udp", ["Udp", "Tcp"], labelKey: "protocols.transport"),
            FormField.Number("destNetwork", 0, labelKey: "protocols.plcNetworkNumber", min: 0, max: 127),
            FormField.Number("destNode", 0, labelKey: "protocols.plcNodeNumber", min: 0, max: 254, helpKey: "protocols.requiredUdpUsuallyLastOctet"),
            FormField.Number("destUnit", 0, labelKey: "protocols.plcUnitNumber", min: 0, max: 255, helpKey: "protocols.text0CpuUnit"),
            FormField.Number("sourceNetwork", 0, labelKey: "protocols.localNetworkNumber", min: 0, max: 127),
            FormField.Number("sourceNode", 0, labelKey: "protocols.localNodeNumber", min: 0, max: 254, helpKey: "protocols.requiredUdpUniqueNetworkWith"),
            FormField.Bool("highWordFirst", false, labelKey: "protocols.text32BitHighWordFirst"),
            FormField.Number("maxGap", 16, labelKey: "protocols.batchReadGapMerge", min: 0, max: 256),
        ],
        AddressPlaceholder: "D100、CIO10.05、W3.00、H10、A100、T5、CNT5",
        AddressHelpKey: "protocols.areaDecimalWordAddressBit",
        LabelKey: "protocols.omronFins");

    public static ProtocolFormSpec Iec104 { get; } = new(
        DefaultPort: 2404,
        Fields:
        [
            FormField.Number("commonAddress", 1, labelKey: "protocols.commonAddressCa", min: 1, max: 65534),
            FormField.Number("originatorAddress", 0, labelKey: "protocols.originatorAddress", min: 0, max: 255),
            FormField.Select("commandMode", "SelectExecute", ["SelectExecute", "Direct"], labelKey: "protocols.commandMode", helpKey: "protocols.selectBeforeOperateSboDirect"),
            FormField.Bool("waitActTerm", true, labelKey: "protocols.waitingActivationTermination", helpKey: "protocols.reportResultUnknownIfActterm"),
            FormField.Number("giIntervalSec", 900, labelKey: "protocols.generalInterrogationPeriodS", min: 0, max: 86400, helpKey: "protocols.text0OnlyAfterConnectOutstation"),
            FormField.Number("counterIntervalSec", 0, labelKey: "protocols.energyInterrogationPeriodS", min: 0, max: 86400),
            FormField.Bool("clockSync", true, labelKey: "protocols.syncClockAfterConnect"),
            FormField.Bool("deviceTimeUtc", true, labelKey: "protocols.outstationTimestampsUtc", capability: "timestamp"),
            FormField.Number("t1Sec", 15, label: "t1 (s)", min: 1, max: 255),
            FormField.Number("t2Sec", 10, label: "t2 (s)", min: 1, max: 255),
            FormField.Number("t3Sec", 20, label: "t3 (s)", min: 1, max: 172800),
            FormField.Number("k", 12, label: "k", min: 1, max: 32767),
            FormField.Number("w", 8, label: "w", min: 1, max: 32767),
        ],
        AddressPlaceholder: "",
        AddressPlaceholderKey: "protocols.mSp1001CmdC",
        AddressHelpKey: "protocols.typeInformationObjectAddressTypes",
        NoticeKey: "protocols.selectBeforeOperateNeedsSeveral",
        LabelKey: "protocols.iec608705104Master");

    public static ProtocolFormSpec BacnetIp { get; } = new(
        DefaultPort: 47808,
        Fields:
        [
            // Below-minimum default is an unset sentinel: clients must omit it until explicitly entered.
            FormField.Number("deviceInstance", -1, labelKey: "protocols.deviceInstance", min: 0, max: 4194302, helpKey: "protocols.targetDeviceObjectInstanceUsed"),
            FormField.Bool("whoIs", true, labelKey: "protocols.whoConnect", helpKey: "protocols.fallBackReadingDeviceObject"),
            FormField.Number("writePriority", 8, labelKey: "protocols.defaultWritePriority", min: 1, max: 16, helpKey: "protocols.text1166ReservedTags"),
            FormField.Bool("readMultiple", true, label: "ReadPropertyMultiple", helpKey: "protocols.fallBackReadpropertyWhenDevice"),
            FormField.Number("maxObjectsPerRequest", 16, labelKey: "protocols.objectsPerRead", min: 1, max: 64),
            FormField.Number("readRetries", 1, labelKey: "protocols.readRetries", min: 0, max: 3, helpKey: "protocols.doNotResendWriteCommands"),
            FormField.Bool("useCov", false, labelKey: "protocols.covSubscription", helpKey: "protocols.subscribeUnconfirmedCovNotificationsSupported", capability: "subscription"),
            FormField.Number("covLifetimeSec", 300, labelKey: "protocols.covSubscriptionLifetimeS", min: 60, max: 28800, capability: "subscription"),
            FormField.Number("localPort", 0, labelKey: "protocols.localUdpPort", min: 0, max: 65535, helpKey: "protocols.text0AutoUse47808If"),
        ],
        AddressPlaceholder: "AI:1、AV:10;pri=12、BO:3、MSV:2",
        AddressHelpKey: "protocols.objecttypeInstancePri116",
        NoticeKey: "protocols.msTpDevicesBehindRouters",
        Label: "BACnet/IP");

    public static ProtocolFormSpec OpcDa { get; } = new(
        DefaultPort: 0,
        Fields:
        [
            FormField.Text("progId", "", labelKey: "protocols.serverProgid", helpKey: "protocols.eGKepwareKepserverexV6"),
            FormField.Text("node", "", labelKey: "protocols.remoteNode", helpKey: "protocols.dcomRemoteHostIpEmpty"),
            FormField.Bool("readFromDevice", false, labelKey: "protocols.readFromDevice", helpKey: "protocols.whenOffReadFromServer"),
            FormField.Number("updateRateMs", 1000, labelKey: "protocols.groupUpdateRateMs", min: 50, max: 3600000),
            FormField.Bool("timestampsUtc", false, labelKey: "protocols.timestampsUtc", helpKey: "protocols.whenOffInterpretedCollectorS", capability: "timestamp"),
        ],
        AddressPlaceholder: "Channel1.Device1.Tag1",
        AddressHelpKey: "protocols.serverSExactItemidCase",
        NoticeKey: "protocols.opcDaDependsWindowsCom",
        LabelKey: "protocols.opcDaWindowsOnly");

    public static ProtocolFormSpec Iec61850 { get; } = new(
        DefaultPort: 102,
        Fields:
        [
            FormField.Bool("useReports", false, labelKey: "protocols.usageReportReserved", helpKey: "protocols.reportsUnread", locked: true, capability: "subscription"),
        ],
        AddressPlaceholder: "IED1LD0/MMXU1.MX.TotW.mag.f",
        AddressHelpKey: "protocols.ldLnFcDoDa",
        NoticeKey: "protocols.noIec61850MmsClient",
        LabelKey: "protocols.iec61850MmsExternalImplementation");

    public static ProtocolFormSpec EtherNetIp { get; } = new(
        DefaultPort: 44818,
        Fields:
        [
            FormField.Select("plcType", "ControlLogix",
                ["ControlLogix", "CompactLogix", "Micro800", "Slc500", "Plc5", "LogixPccc", "MicroLogix", "Omron"],
                labelKey: "protocols.plcType"),
            FormField.Text("path", "1,0", labelKey: "protocols.backplanePath", placeholder: "1,0", helpKey: "protocols.controllogixCompactlogixUseBackplanePath"),
            FormField.Bool("allowPacking", true, labelKey: "protocols.allowCipMultiRequestPacking"),
        ],
        AddressPlaceholder: "MyTag、MyArray[3]、Program:MainProgram.MyTag、N7:4",
        AddressHelpKey: "protocols.cipTagNameEG",
        NoticeKey: "protocols.ethernetIpUsesTcp44818",
        Label: "EtherNet/IP");

    public static ProtocolFormSpec Inovance { get; } = new(
        DefaultPort: 502,
        Fields:
        [
            FormField.Select("series", "H3U", ["H3U", "H5U", "Easy", "AM", "AC"], labelKey: "protocols.inovanceSeries", helpKey: "protocols.inovanceSeriesHelp"),
            FormField.Select("transport", "Tcp", ["Tcp", "Rtu"], labelKey: "protocols.transport", helpKey: "protocols.inovanceTransportHelp"),
            FormField.Number("maxGap", 16, labelKey: "protocols.batchReadGapMerge", min: 0, max: 256),
        ],
        AddressPlaceholder: "D10、M100、X10、MW0、QX0.0、IX0.0",
        AddressHelpKey: "protocols.inovanceAddressHelp",
        NoticeKey: "protocols.inovanceNotice",
        LabelKey: "protocols.inovanceLabel");

    public static ProtocolFormSpec Xinje { get; } = new(
        DefaultPort: 502,
        Fields:
        [
            FormField.Select("series", "XC", ["XC", "XD", "XL"], labelKey: "protocols.xinjeSeries", helpKey: "protocols.xinjeSeriesHelp"),
            FormField.Select("transport", "Tcp", ["Tcp", "Rtu"], labelKey: "protocols.transport", helpKey: "protocols.inovanceTransportHelp"),
            FormField.Number("maxGap", 16, labelKey: "protocols.batchReadGapMerge", min: 0, max: 256),
        ],
        AddressPlaceholder: "D10、D10.3、M100、X10、Y0、TD0、FD0",
        AddressHelpKey: "protocols.xinjeAddressHelp",
        NoticeKey: "protocols.xinjeNotice",
        LabelKey: "protocols.xinjeLabel");

    public static ProtocolFormSpec Delta { get; } = new(
        DefaultPort: 502,
        Fields:
        [
            FormField.Select("series", "DVP", ["DVP", "AS"], labelKey: "protocols.deltaSeries", helpKey: "protocols.deltaSeriesHelp"),
            FormField.Select("transport", "Tcp", ["Tcp", "Rtu"], labelKey: "protocols.transport", helpKey: "protocols.inovanceTransportHelp"),
            FormField.Number("maxGap", 16, labelKey: "protocols.batchReadGapMerge", min: 0, max: 256),
        ],
        AddressPlaceholder: "D10、D10.3、M100、X10、Y0、X0.0",
        AddressHelpKey: "protocols.deltaAddressHelp",
        NoticeKey: "protocols.deltaNotice",
        LabelKey: "protocols.deltaLabel");

    public static ProtocolFormSpec Dnp3 { get; } = new(
        DefaultPort: 20000,
        Fields:
        [
            FormField.Number("localAddress", 1, labelKey: "protocols.dnp3LocalAddress", min: 0, max: 65535),
            FormField.Number("remoteAddress", 1, labelKey: "protocols.dnp3RemoteAddress", min: 0, max: 65535),
            FormField.Number("eventIntervalSec", 5, labelKey: "protocols.dnp3EventInterval", min: 0, max: 86400, helpKey: "protocols.dnp3EventIntervalHelp"),
            FormField.Number("integrityIntervalSec", 900, labelKey: "protocols.dnp3IntegrityInterval", min: 0, max: 86400, helpKey: "protocols.dnp3IntegrityIntervalHelp"),
            FormField.Bool("clockSync", true, labelKey: "protocols.dnp3ClockSync", helpKey: "protocols.dnp3ClockSyncHelp"),
            FormField.Bool("deviceTimeUtc", true, labelKey: "protocols.dnp3DeviceTimeUtc", capability: "timestamp"),
            FormField.Bool("enableUnsolicited", false, labelKey: "protocols.dnp3Unsolicited", helpKey: "protocols.dnp3UnsolicitedHelp", capability: "subscription"),
        ],
        AddressPlaceholder: "",
        AddressPlaceholderKey: "protocols.dnp3AddressPlaceholder",
        AddressHelpKey: "protocols.dnp3AddressHelp",
        NoticeKey: "protocols.dnp3Notice",
        LabelKey: "protocols.dnp3Label");

    public static ProtocolFormSpec Keyence { get; } = new(
        DefaultPort: 8501,
        Fields:
        [
            FormField.Number("maxBatch", 64, labelKey: "protocols.keyenceMaxBatch", min: 1, max: 256, helpKey: "protocols.keyenceMaxBatchHelp"),
        ],
        AddressPlaceholder: "",
        AddressPlaceholderKey: "protocols.keyenceAddressPlaceholder",
        AddressHelpKey: "protocols.keyenceAddressHelp",
        NoticeKey: "protocols.keyenceNotice",
        LabelKey: "protocols.keyenceLabel");
}
