using System.Text;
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
        Assert.Equal(0, document.Truncated);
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

    [Fact]
    public void AttributeCapIsReportedInsteadOfSilentlyStopping()
    {
        var xml = new StringBuilder();
        xml.Append("""<?xml version="1.0"?><SCL><IED name="IED1"><AccessPoint name="S1"><Server><LDevice inst="LD0"><LN lnClass="GGIO" inst="1" lnType="X">""");
        for (var i = 0; i < Iec61850Scl.MaxAttributes + 1; i++)
            xml.Append("<DOI name=\"Ind").Append(i.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append("\"><DAI name=\"stVal\" fc=\"ST\" bType=\"BOOLEAN\"/></DOI>");
        xml.Append("</LN></LDevice></Server></AccessPoint></IED></SCL>");

        Assert.True(Iec61850Scl.TryParse(xml.ToString(), out var document, out var error), error);
        Assert.Equal(Iec61850Scl.MaxAttributes, document.Attributes.Count);
        Assert.Equal(1, document.Truncated);
        Assert.Equal("IED1LD0/GGIO1.ST.Ind0.stVal", document.Attributes[0].NodeId);
    }

    [Fact]
    public void RecursiveTemplateExpansionStopsAtTheLeafBudget()
    {
        const string xml = """
            <?xml version="1.0"?>
            <SCL>
              <IED name="IED1"><AccessPoint name="S1"><Server><LDevice inst="LD0">
                <LN lnClass="GGIO" inst="1" lnType="LN1"/>
              </LDevice></Server></AccessPoint></IED>
              <DataTypeTemplates>
                <LNodeType id="LN1" lnClass="GGIO"><DO name="A" type="Wide"/></LNodeType>
                <DOType id="Wide" cdc="MV">
                  <DA name="f" bType="FLOAT32" fc="MX"/>
                  <SDO name="S0" type="Wide"/><SDO name="S1" type="Wide"/>
                  <SDO name="S2" type="Wide"/><SDO name="S3" type="Wide"/>
                  <SDO name="S4" type="Wide"/><SDO name="S5" type="Wide"/>
                  <SDO name="S6" type="Wide"/><SDO name="S7" type="Wide"/>
                </DOType>
              </DataTypeTemplates>
            </SCL>
            """;

        Assert.True(Iec61850Scl.TryParse(xml, out var document, out var error), error);
        Assert.True(document.Attributes.Count > 0);
        Assert.True(document.Attributes.Count <= Iec61850Scl.MaxAttributes);
        Assert.True(document.Truncated > 0);
    }

    [Fact]
    public async Task ReadStopsAfterOneBytePastTheCap()
    {
        var stream = new CountingStream();
        var read = await Iec61850Scl.ReadUtf8LimitedAsync(stream, 100);
        Assert.True(read.TooLarge);
        Assert.Null(read.Text);
        Assert.Equal(101, stream.ReadBytes);

        using var exact = new MemoryStream("ok"u8.ToArray());
        var text = await Iec61850Scl.ReadUtf8LimitedAsync(exact, 2);
        Assert.False(text.TooLarge);
        Assert.Equal("ok", text.Text);
    }

    [Fact]
    public void RejectsDtdExternalEntitiesAndMalformedXml()
    {
        const string dtd = """
            <?xml version="1.0"?>
            <!DOCTYPE SCL [<!ENTITY xxe SYSTEM "file:///c:/windows/win.ini">]>
            <SCL><IED name="IED1">&xxe;</IED></SCL>
            """;
        Assert.False(Iec61850Scl.TryParse(dtd, out _, out var dtdError));
        Assert.Contains("无法解析", dtdError);

        const string externalDtd = """<?xml version="1.0"?><!DOCTYPE SCL SYSTEM "http://127.0.0.1:1/evil.dtd"><SCL><IED name="IED1"/></SCL>""";
        Assert.False(Iec61850Scl.TryParse(externalDtd, out _, out var externalError));
        Assert.Contains("无法解析", externalError);

        // 截断、标签不匹配、非 SCL 根元素、重复 IED 名称（不区分大小写）均拒绝并给出可定位的错误。
        Assert.False(Iec61850Scl.TryParse("<SCL><IED name=\"IED1\"><AccessPoint name=\"S1\">", out _, out var truncated));
        Assert.Contains("无法解析", truncated);
        Assert.False(Iec61850Scl.TryParse("<SCL><IED name=\"IED1\"></SCL>", out _, out var mismatched));
        Assert.Contains("无法解析", mismatched);
        Assert.False(Iec61850Scl.TryParse("<SCL><IED name=\"IED1\"/><IED name=\"ied1\"/></SCL>", out _, out var duplicate));
        Assert.Contains("重复", duplicate);
    }

    [Fact]
    public void RejectsExcessiveNestingDepthAndElementCount()
    {
        // 超过 MaxXmlDepth 的深层嵌套：在 DOM 构建前由 XmlReader 预扫描拒绝，不会递归爆栈。
        var deep = new StringBuilder("<SCL><IED name=\"IED1\">");
        var levels = Iec61850Scl.MaxXmlDepth + 5;
        for (var i = 0; i < levels; i++) deep.Append("<a>");
        for (var i = 0; i < levels; i++) deep.Append("</a>");
        deep.Append("</IED></SCL>");
        Assert.False(Iec61850Scl.TryParse(deep.ToString(), out _, out var depthError));
        Assert.Contains("嵌套层级", depthError);

        // 刚好在上限内的深度可以正常解析（无 LN/模板，得到空属性集而不是错误）。
        var okDepth = new StringBuilder("<SCL><IED name=\"IED1\">");
        for (var i = 0; i < Iec61850Scl.MaxXmlDepth - 2; i++) okDepth.Append("<a>");
        for (var i = 0; i < Iec61850Scl.MaxXmlDepth - 2; i++) okDepth.Append("</a>");
        okDepth.Append("</IED></SCL>");
        Assert.True(Iec61850Scl.TryParse(okDepth.ToString(), out var depthDoc, out var okDepthError), okDepthError);
        Assert.Equal(["IED1"], depthDoc.IedNames);

        // 超过 MaxXmlElements 的元素轰炸同样在预扫描阶段拒绝。
        var flood = new StringBuilder("<SCL><IED name=\"IED1\">");
        for (var i = 0; i < Iec61850Scl.MaxXmlElements; i++) flood.Append("<a/>");
        flood.Append("</IED></SCL>");
        Assert.False(Iec61850Scl.TryParse(flood.ToString(), out _, out var countError));
        Assert.Contains("元素数量", countError);
    }

    private sealed class CountingStream : Stream
    {
        public int ReadBytes { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            Array.Fill(buffer, (byte)'A', offset, count);
            ReadBytes += count;
            return count;
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var temp = new byte[buffer.Length];
            var read = Read(temp, 0, temp.Length);
            temp.AsSpan(0, read).CopyTo(buffer.Span);
            return new ValueTask<int>(read);
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
