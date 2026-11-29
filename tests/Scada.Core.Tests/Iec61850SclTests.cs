using Scada.Core.Enums;
using Scada.Core.Protocols;

namespace Scada.Core.Tests;

public class Iec61850SclTests
{
    private const string Sample = """
        <?xml version="1.0" encoding="UTF-8"?>
        <SCL xmlns="http://www.iec.ch/61850/2003/SCL">
          <IED name="IED1">
            <AccessPoint name="S1">
              <Server>
                <LDevice inst="LD0">
                  <LN0 lnClass="LLN0" inst="" lnType="LN0"/>
                  <LN lnClass="MMXU" inst="1" lnType="MMXU1"/>
                  <LN lnClass="CSWI" inst="1" lnType="CSWI1"/>
                </LDevice>
              </Server>
            </AccessPoint>
          </IED>
          <DataTypeTemplates>
            <LNodeType id="LN0" lnClass="LLN0">
              <DO name="Mod" type="INC"/>
            </LNodeType>
            <LNodeType id="MMXU1" lnClass="MMXU">
              <DO name="TotW" type="MV"/>
            </LNodeType>
            <LNodeType id="CSWI1" lnClass="CSWI">
              <DO name="Pos" type="DPC"/>
            </LNodeType>
            <DOType id="MV" cdc="MV">
              <DA name="mag" bType="Struct" type="AnalogueValue" fc="MX"/>
              <DA name="q" bType="Quality" fc="MX"/>
            </DOType>
            <DOType id="DPC" cdc="DPC">
              <DA name="stVal" bType="BOOLEAN" fc="ST"/>
              <DA name="ctlVal" bType="BOOLEAN" fc="CO"/>
            </DOType>
            <DOType id="INC" cdc="INC">
              <DA name="stVal" bType="INT32" fc="ST"/>
            </DOType>
            <DAType id="AnalogueValue">
              <BDA name="f" bType="FLOAT32"/>
            </DAType>
          </DataTypeTemplates>
        </SCL>
        """;

    [Fact]
    public void ParsesIedAndGeneratesExistingNodeIdRules()
    {
        Assert.True(Iec61850Scl.TryParse(Sample, out var document, out var error), error);
        Assert.Equal(["IED1"], document.IedNames);
        var byId = document.Attributes.ToDictionary(x => x.NodeId);
        Assert.True(byId.ContainsKey("IED1LD0/LLN0.ST.Mod.stVal"));
        Assert.True(byId.ContainsKey("IED1LD0/MMXU1.MX.TotW.mag.f"));
        Assert.True(byId.ContainsKey("IED1LD0/MMXU1.MX.TotW.q"));
        Assert.True(byId.ContainsKey("IED1LD0/CSWI1.ST.Pos.stVal"));
        Assert.True(byId.ContainsKey("IED1LD0/CSWI1.CO.Pos.ctlVal"));

        var power = byId["IED1LD0/MMXU1.MX.TotW.mag.f"];
        Assert.Equal("IED1", power.IedName);
        Assert.Equal("IED1LD0", power.LogicalDevice);
        Assert.Equal("MMXU1", power.LogicalNode);
        Assert.Equal("MX", power.Fc);
        Assert.Equal("TotW.mag.f", power.Path);
        Assert.Equal(TagDataType.Float, power.DataType);
        Assert.False(power.Writable);
        Assert.True(Iec61850Reference.TryParse(power.NodeId, out var parsed, out _));
        Assert.Equal(power.LogicalDevice, parsed.LogicalDevice);
        Assert.Equal("TotW.mag.f", parsed.Path);

        var ctl = byId["IED1LD0/CSWI1.CO.Pos.ctlVal"];
        Assert.Equal(TagDataType.Bool, ctl.DataType);
        Assert.True(ctl.Writable);
        Assert.Equal("CSWI1_Pos_ctlVal", ctl.SuggestedName);

        var quality = byId["IED1LD0/MMXU1.MX.TotW.q"];
        Assert.Equal(TagDataType.Int32, quality.DataType);
    }

    [Fact]
    public void RejectsInvalidOrEmptyDocuments()
    {
        Assert.False(Iec61850Scl.TryParse("", out _, out var empty));
        Assert.Contains("空", empty);
        Assert.False(Iec61850Scl.TryParse("<root/>", out _, out var root));
        Assert.Contains("根元素", root);
        Assert.False(Iec61850Scl.TryParse("<SCL></SCL>", out _, out var missing));
        Assert.Contains("IED", missing);
        Assert.False(Iec61850Scl.TryParse("<SCL>", out _, out var xml));
        Assert.Contains("无法解析", xml);
    }
}
