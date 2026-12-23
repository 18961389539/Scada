using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Scada.Core.Enums;

namespace Scada.Engine.IncidentReplay;

/// <summary>故障分析报告生成（Markdown）。在线查看与离线包共用同一份内容。</summary>
public static class IncidentReportBuilder
{
    public static string Build(IncidentPackageData package)
    {
        var m = package.Manifest;
        var sb = new StringBuilder();
        sb.AppendLine($"# 故障分析报告 · {m.Id}");
        sb.AppendLine();
        sb.AppendLine("> 只读回放材料：本报告与随附故障包不含任何控制写入能力，禁止据此向真实 PLC 写入。");
        sb.AppendLine();
        sb.AppendLine("## 1. 基本信息");
        sb.AppendLine();
        sb.AppendLine($"| 项目 | 内容 |");
        sb.AppendLine($"|---|---|");
        sb.AppendLine($"| 触发来源 | {m.Trigger.Kind} |");
        sb.AppendLine($"| 触发时间（UTC） | {Utc(m.Trigger.TriggerTs)} |");
        sb.AppendLine($"| 触发原因 | {m.Trigger.Reason} |");
        sb.AppendLine($"| 操作人 | {m.Trigger.Operator ?? "—"} |");
        sb.AppendLine($"| 回放窗口（UTC） | {Utc(m.WindowFromTs)} ～ {Utc(m.WindowToTs)}（前 {Math.Round((m.Trigger.TriggerTs - m.WindowFromTs) / 1000.0)} 秒 / 后 {Math.Round((m.WindowToTs - m.Trigger.TriggerTs) / 1000.0)} 秒） |");
        sb.AppendLine($"| 原始样本数 / 测点数 | {m.SampleCount} / {m.TagCount} |");
        sb.AppendLine($"| 样本 SHA-256 | `{m.SamplesSha256}` |");
        var configHashText = m.Engineering.ConfigContentSha256 is null ? "无哈希"
            : m.Engineering.ConfigContentSha256.Length > 16 ? m.Engineering.ConfigContentSha256[..16] + "…"
            : m.Engineering.ConfigContentSha256;
        sb.AppendLine($"| 工程版本 | 产品 {m.Engineering.ProductVersion}；站点 {m.Engineering.SiteName}；配置版本 {(m.Engineering.ConfigVersionId?.ToString() ?? "未记录")}（{configHashText}） |");
        sb.AppendLine();

        sb.AppendLine("## 2. 时间精度与缺失数据声明");
        sb.AppendLine();
        sb.AppendLine($"- 时间戳来源：`{m.Precision.TimestampSource}`；是否插值：`{m.Precision.Interpolated}`。");
        sb.AppendLine($"- 全局合并时间轴精度：最小 {m.Precision.ActualMinIntervalMs?.ToString() ?? "未知"} ms，中位 {m.Precision.ActualMedianIntervalMs?.ToString() ?? "未知"} ms，最大 {m.Precision.ActualMaxIntervalMs?.ToString() ?? "未知"} ms；标称间隔 {m.Precision.NominalSampleIntervalMs?.ToString() ?? "未知"} ms。");
        sb.AppendLine($"- {m.Precision.Note}");
        sb.AppendLine();
        sb.AppendLine("### 逐测点采样周期、缺口与可信度");
        if (m.TagProfiles.Count == 0)
            sb.AppendLine("- 本故障包未记录逐测点采样画像（旧版本故障包），回放时按各测点实际采样间隔现算。");
        else
        {
            sb.AppendLine("| 测点 | 配置周期(ms) | 实际周期(ms) | 最大间隔(ms) | 抖动(ms) | 缺口(段) | 估算缺失(点) | 过期状态 | 可信度 | 说明 |");
            sb.AppendLine("|---|---|---|---|---|---|---|---|---|---|");
            foreach (var p in m.TagProfiles)
            {
                var reasons = p.CredibilityReasons is { Count: > 0 } ? string.Join("；", p.CredibilityReasons) : "—";
                sb.AppendLine($"| #{p.TagId} | {p.ConfiguredPeriodMs?.ToString() ?? "未记录"} | {p.ActualPeriodMs?.ToString() ?? "未知"} | {p.ActualMaxIntervalMs?.ToString() ?? "未知"} | {p.SamplingJitterMs?.ToString() ?? "未知"} | {p.GapCount} | {p.EstimatedMissingSamples} | {p.StaleState} | {p.CredibilityScore.ToString("0.000", CultureInfo.InvariantCulture)}（{p.CredibilityGrade}） | {Escape(reasons)} |");
            }
        }
        sb.AppendLine($"- 显式缺口 {m.Gaps.Count} 段：");
        if (m.Gaps.Count == 0) sb.AppendLine("  - 无已识别缺口（不代表采样必然无丢失，请结合数据源状态核对）。");
        foreach (var g in m.Gaps.Take(50))
            sb.AppendLine($"  - `{Utc(g.FromTs)}` ～ `{Utc(g.ToTs)}` · `{g.Reason}` · {(g.TagId is int gapTag ? $"测点 #{gapTag} · " : "全局 · ")}{g.Detail ?? ""}");
        foreach (var s in m.SourceStatus.Where(x => !x.Available))
            sb.AppendLine($"- 数据源不可用：`{s.Source}` — {s.Error}");
        sb.AppendLine();

        sb.AppendLine("## 3. 报警发生顺序（首发优先）");
        sb.AppendLine();
        var alarms = package.Timeline.Where(x => x.Kind == "alarm").OrderBy(x => x.Ts).ToList();
        if (alarms.Count == 0) sb.AppendLine("- 窗口内未记录到报警事件（如报警来源不可用，见第 2 节）。");
        for (var i = 0; i < alarms.Count; i++)
        {
            var a = alarms[i];
            sb.AppendLine($"{i + 1}. `{Utc(a.Ts)}` — {a.Title} {a.Detail}");
        }
        if (m.MergedTriggers.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("### 触发合并记录（冷却窗口内并入本次故障包）");
            foreach (var merged in m.MergedTriggers)
            {
                var eventId = merged.AlarmEventId?.ToString() ?? merged.DowntimeEventId?.ToString() ?? "—";
                sb.AppendLine($"- `{Utc(merged.TriggerTs)}` [{merged.Kind}] {merged.Reason} — 事件 #{eventId}，未单独生成故障包");
            }
        }
        sb.AppendLine();

        sb.AppendLine("## 4. 操作员操作与配方参数");
        sb.AppendLine();
        var ops = package.Timeline.Where(x => x.Kind is "operator-action" or "recipe").OrderBy(x => x.Ts).ToList();
        if (ops.Count == 0) sb.AppendLine("- 窗口内未记录到操作员操作或配方下发。");
        foreach (var o in ops.Take(100))
            sb.AppendLine($"- `{Utc(o.Ts)}` [{o.Kind}] {o.Title} — {o.Detail}");
        if (m.Engineering.Recipes.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("配方参数快照：");
            foreach (var r in m.Engineering.Recipes)
                sb.AppendLine($"- {r.Name} v{r.Version}：{(r.Parameters.Count == 0 ? "参数明细未留存" : string.Join("，", r.Parameters.Select(x => $"{x.Key}={x.Value}")))}");
        }
        sb.AppendLine();

        sb.AppendLine("## 5. 通信质量与设备运行状态");
        sb.AppendLine();
        var comms = package.Timeline.Where(x => x.Kind is "communication" or "equipment-stop" or "precision-note")
            .OrderBy(x => x.Ts).ToList();
        if (comms.Count == 0) sb.AppendLine("- 窗口内未记录到持久化通信诊断或停机事件。");
        foreach (var c in comms.Take(100))
            sb.AppendLine($"- `{Utc(c.Ts)}` [{c.Kind}] {c.Title}{(c.Detail.Length > 0 ? " — " + c.Detail : "")}");
        sb.AppendLine();

        sb.AppendLine("## 6. 工程版本与画面还原依据");
        sb.AppendLine();
        sb.AppendLine($"- 产品版本：{m.Engineering.ProductVersion}；站点：{m.Engineering.SiteName}");
        sb.AppendLine($"- 配置版本：#{m.Engineering.ConfigVersionId?.ToString() ?? "—"}，时间 {Utc(m.Engineering.ConfigVersionTs)}，内容哈希 `{m.Engineering.ConfigContentSha256 ?? "—"}`，备注 {m.Engineering.ConfigVersionNote ?? "—"}");
        sb.AppendLine($"- 画面发布版本 {m.Engineering.Screens.Count} 个：" +
            (m.Engineering.Screens.Count == 0 ? "未获取" : string.Join("；", m.Engineering.Screens.Take(20).Select(x => $"{x.Name} r{x.Revision}"))));
        sb.AppendLine($"- 设备清单 {m.Engineering.Devices.Count} 台（协议/地址/在线状态为触发时刻快照）。");
        sb.AppendLine();
        sb.AppendLine("## 7. 完整时间线");
        sb.AppendLine();
        sb.AppendLine("| UTC 时间 | 类别 | 标题 | 明细 |");
        sb.AppendLine("|---|---|---|---|");
        foreach (var e in package.Timeline.Take(300))
            sb.AppendLine($"| {Utc(e.Ts)} | {e.Kind} | {Escape(e.Title)} | {Escape(e.Detail)} |");
        if (package.Timeline.Count > 300)
            sb.AppendLine($"| … | … | 其余 {package.Timeline.Count - 300} 条见 timeline.json | … |");
        return sb.ToString();
    }

    private static string Utc(long? ts) => ts is null || ts <= 0
        ? "—"
        : DateTimeOffset.FromUnixTimeMilliseconds(ts.Value).ToString("yyyy-MM-dd HH:mm:ss.fff'Z'");

    private static string Escape(string text) => text.Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");
}

/// <summary>
/// 导出独立离线故障包：把清单、原始样本、时间线、上下文、报告与自包含离线查看器打成 zip。
/// 另一台电脑解压后双击 viewer.html 即可离线回放，无需服务器、数据库或外网资源。
/// </summary>
public sealed class IncidentExportService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly IncidentSnapshotStore _store;
    private readonly IncidentReplayService _replay;
    private readonly string _exportRoot;

    public IncidentExportService(IncidentSnapshotStore store, IncidentReplayService replay, string historyRoot)
    {
        _store = store;
        _replay = replay;
        _exportRoot = Path.Combine(historyRoot, "incident-exports");
        Directory.CreateDirectory(_exportRoot);
    }

    public async Task<string> ExportAsync(string incidentId, CancellationToken cancellationToken = default)
    {
        var package = await _replay.LoadAsync(incidentId, cancellationToken);
        var files = await _store.ReadFilesAsync(incidentId, cancellationToken);
        var target = Path.Combine(_exportRoot, $"{incidentId}.zip");
        var tmp = target + ".tmp";

        var payload = new
        {
            manifest = package.Manifest,
            samples = package.Samples,
            timeline = package.Timeline,
            engineering = package.Engineering,
            report = files.GetValueOrDefault("report.md", ""),
            readonlyPlayback = true,
            supportedSpeeds = new[] { 0.1, 0.5, 1.0, 5.0 }
        };
        var payloadJson = JsonSerializer.Serialize(payload, JsonOptions);
        var viewer = OfflineViewerHtml.Replace("__INCIDENT_PAYLOAD__",
            payloadJson.Replace("<", "\\u003c").Replace(">", "\\u003e").Replace("&", "\\u0026"),
            StringComparison.Ordinal);

        var checksums = new StringBuilder();
        foreach (var (name, content) in files.OrderBy(x => x.Key, StringComparer.Ordinal))
            checksums.AppendLine($"{IncidentSnapshotStore.Sha256Hex(content)}  {name}");
        checksums.AppendLine($"{IncidentSnapshotStore.Sha256Hex(viewer)}  viewer.html");

        await using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            foreach (var (name, content) in files)
                await AddAsync(zip, name, content, cancellationToken);
            await AddAsync(zip, "viewer.html", viewer, cancellationToken);
            await AddAsync(zip, "checksums.sha256", checksums.ToString(), cancellationToken);
            await AddAsync(zip, "README.txt",
                "故障现场回放独立离线包（只读）\n" +
                "1. 解压后用浏览器直接打开 viewer.html，无需服务器、数据库或外网。\n" +
                "2. 支持 0.1/0.5/1/5 倍速、时间轴拖动、逐采样点、报警顺序、多测点同步趋势与故障分析报告。\n" +
                "3. 回放全程只读，禁止向真实 PLC 写入；缺失区间与原始采样精度在界面中明确标注。\n" +
                "4. 可用 sha256sum -c checksums.sha256 核对文件完整性。\n",
                cancellationToken);
        }
        File.Move(tmp, target, overwrite: true);
        return target;
    }

    private static async Task AddAsync(ZipArchive zip, string entryName, string content, CancellationToken cancellationToken)
    {
        var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        await using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        await writer.WriteAsync(content.AsMemory(), cancellationToken);
    }

    /// <summary>自包含离线查看器：零外链、零框架、零网络请求，双击即可离线回放。</summary>
    internal const string OfflineViewerHtml = """
<!DOCTYPE html>
<html lang="zh-CN"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>故障现场回放 · 只读</title>
<style>
:root{color-scheme:dark;--bg:#0f141b;--panel:#161d27;--line:#2a3545;--text:#e6edf6;--dim:#93a4b8;--accent:#4da3ff;--warn:#f0a63a;--bad:#ff6b6b;--ok:#3ddc97}
*{box-sizing:border-box}body{margin:0;background:var(--bg);color:var(--text);font:13px/1.5 "Segoe UI",system-ui,sans-serif}
header{display:flex;justify-content:space-between;align-items:center;gap:12px;padding:10px 16px;background:#202a38;border-bottom:1px solid var(--line);flex-wrap:wrap}
.ro{background:#4a2b18;color:#ffcf8a;border:1px solid #8a5326;padding:4px 10px;border-radius:6px;font-weight:600}
main{display:grid;grid-template-columns:1fr 380px;gap:12px;padding:12px;height:calc(100vh - 140px)}
@media(max-width:1000px){main{grid-template-columns:1fr;height:auto}}
.card{background:var(--panel);border:1px solid var(--line);border-radius:8px;padding:12px;overflow:auto}
h2{margin:0 0 8px;font-size:14px;color:#cfe0f5}h3{margin:10px 0 6px;font-size:12px;color:var(--dim)}
.bar{display:flex;align-items:center;gap:8px;padding:10px 16px;background:var(--panel);border-top:1px solid var(--line);flex-wrap:wrap}
button{background:#263447;color:var(--text);border:1px solid #3b4e68;border-radius:5px;padding:5px 10px;cursor:pointer}button:hover{background:#31445d}button.active{background:var(--accent);color:#081522;border-color:var(--accent)}
input[type=range]{flex:1;min-width:180px;accent-color:var(--accent)}select{background:#263447;color:var(--text);border:1px solid #3b4e68;border-radius:5px;padding:5px}
table{width:100%;border-collapse:collapse;font-size:12px}th,td{padding:5px 6px;border-bottom:1px solid var(--line);text-align:left}th{color:var(--dim);font-weight:600;position:sticky;top:0;background:var(--panel)}
.tag-missing{color:var(--bad)}.tag-stale{color:var(--warn)}.tag-observed{color:var(--ok)}
.gap{background:#3a221b;border-left:3px solid var(--bad);padding:5px 8px;margin:4px 0;border-radius:3px}
.kv{display:grid;grid-template-columns:120px 1fr;gap:4px 10px;font-size:12px}.kv span:nth-child(odd){color:var(--dim)}
pre{white-space:pre-wrap;word-break:break-word;font:11px/1.45 ui-monospace,Consolas,monospace;color:#c7d6e8;margin:0}
.tabs{display:flex;gap:6px;margin-bottom:10px}.tab{padding:4px 9px}
svg{width:100%;height:220px;background:#101822;border:1px solid var(--line);border-radius:5px}
</style></head><body>
<header><div><strong id="title">故障现场回放</strong> <span id="meta" style="color:var(--dim)"></span></div><div class="ro">只读回放 · 禁止向真实 PLC 写入</div></header>
<main>
<section class="card">
<div class="tabs"><button class="tab active" data-tab="frame">测点状态</button><button class="tab" data-tab="trend">多测点趋势</button><button class="tab" data-tab="report">故障分析报告</button></div>
<div id="tab-frame">
<h2 id="frameTime"></h2><div id="precision" style="color:var(--dim);margin-bottom:8px"></div>
<div id="gaps"></div>
<table><thead><tr><th>测点</th><th>值</th><th>质量</th><th>采样时间</th><th>采样周期</th><th>过期阈值</th><th>可信度</th><th>状态</th></tr></thead><tbody id="frameRows"></tbody></table>
</div>
<div id="tab-trend" style="display:none"><h2>多测点同步趋势（原始采样，未插值）</h2><div id="trendControls"></div><svg id="trendSvg" viewBox="0 0 900 220"></svg><div id="trendNote" style="color:var(--dim)"></div></div>
<div id="tab-report" style="display:none"><pre id="reportText"></pre></div>
</section>
<aside class="card">
<h2>报警发生顺序与事件时间线</h2><div id="timeline"></div>
<h3>工程版本</h3><div class="kv" id="engineering"></div>
</aside>
</main>
<div class="bar">
<button id="play">▶ 播放</button><button id="prev">◀ 上一点</button><button id="next">下一点 ▶</button>
<input id="seek" type="range"><span id="pos" style="min-width:190px;color:var(--dim)"></span>
<span>倍速</span><select id="speed"><option value="0.1">0.1×</option><option value="0.5">0.5×</option><option value="1" selected>1×</option><option value="5">5×</option></select>
</div>
<script id="incident-data" type="application/json">__INCIDENT_PAYLOAD__</script>
<script>
const D=JSON.parse(document.getElementById('incident-data').textContent);
const M=D.manifest,S=D.samples,T=D.timeline,E=D.engineering,P=Object.fromEntries((M.TagProfiles||[]).map(p=>[p.TagId,p]));
const times=[...new Set(S.map(s=>s.Ts))].sort((a,b)=>a-b);
const tagIds=[...new Set(S.map(s=>s.TagId))].sort((a,b)=>a-b);
let cur=M.Trigger.TriggerTs, playing=false, timer=null, lastTick=0, speed=1;
const fmt=t=>new Date(t).toISOString().replace('T',' ').slice(0,23)+'Z';
const qName=q=>({0:'Good',1:'Bad',2:'CommFailure',3:'Uncertain'}[q]??String(q));
document.getElementById('title').textContent='故障现场回放 · '+M.Id;
document.getElementById('meta').textContent='窗口 '+fmt(M.WindowFromTs)+' ~ '+fmt(M.WindowToTs)+' · 样本 '+M.SampleCount+' 条 · 缺口 '+M.Gaps.length+' 段';
const seek=document.getElementById('seek');seek.min=M.WindowFromTs;seek.max=M.WindowToTs;seek.value=cur;
document.getElementById('precision').textContent='时间精度：'+M.Precision.TimestampSource+'｜插值：'+M.Precision.Interpolated+'｜全局合并时间轴间隔(中位) '+(M.Precision.ActualMedianIntervalMs??'未知')+'ms｜逐测点周期/缺口/过期阈值/可信度见下表｜'+M.Precision.Note;
const eng=document.getElementById('engineering');
eng.innerHTML='';for(const [k,v] of [['产品版本',E.ProductVersion],['站点',E.SiteName],['配置版本',E.ConfigVersionId??'—'],['配置哈希',E.ConfigContentSha256??'—'],['配置时间',E.ConfigVersionTs?fmt(E.ConfigVersionTs):'—'],['画面版本',(E.Screens||[]).map(x=>x.Name+' r'+x.Revision).join(', ')||'—'],['配方',(E.Recipes||[]).map(x=>x.Name+' v'+x.Version+': '+Object.entries(x.Parameters||{}).map(([k,v])=>k+'='+v).join(', ')).join('；')||'—'],['样本SHA-256',M.SamplesSha256]]){const a=document.createElement('span');a.textContent=k;const b=document.createElement('span');b.textContent=v;eng.append(a,b);}
function render(){
  seek.value=cur;
  document.getElementById('frameTime').textContent='回放时刻（原始采样时间） '+fmt(cur);
  document.getElementById('pos').textContent=fmt(cur)+' · '+(tagIds.length)+' 测点';
  const rows=tagIds.map(id=>{
    const prof=P[id]||{};
    const arr=S.filter(s=>s.TagId===id&&s.Ts<=cur);
    const s=arr.length?arr[arr.length-1]:null;
    const stale=prof.StaleAfterMs??Math.max(1,(prof.ConfiguredPeriodMs||prof.ActualPeriodMs||M.Precision.ActualMedianIntervalMs||1000)*3);
    const state=!s?'missing':(cur-s.Ts>stale?'stale':'observed');
    const period=(prof.ConfiguredPeriodMs??'—')+' / '+(prof.ActualPeriodMs??'—')+'ms';
    const cred=prof.CredibilityScore!==undefined?(prof.CredibilityScore+' ('+(prof.CredibilityGrade||'—')+')'):'—';
    return `<tr><td>#${id}</td><td>${s?(s.Text??s.Value):'—'}</td><td>${s?qName(s.Quality):'—'}</td><td>${s?fmt(s.Ts):'—'}</td><td>${period}</td><td>${stale}ms</td><td>${cred}</td><td class="tag-${state}">${state}</td></tr>`;
  }).join('');
  document.getElementById('frameRows').innerHTML=rows;
  const active=M.Gaps.filter(g=>g.FromTs<=cur&&g.ToTs>=cur);
  document.getElementById('gaps').innerHTML=active.map(g=>`<div class="gap">数据缺口 ${fmt(g.FromTs)} ~ ${fmt(g.ToTs)} · ${g.Reason} · ${g.Detail||''}（不插值）</div>`).join('');
  const alarms=T.filter(x=>x.Ts<=cur&&x.Kind==='alarm').sort((a,b)=>a.Ts-b.Ts);
  document.getElementById('timeline').innerHTML=`<h3>报警顺序 (${alarms.length})</h3>`+
    alarms.map((a,i)=>`<div style="margin:4px 0"><span style="color:var(--dim)">${i+1}. ${fmt(a.Ts)}</span> ${a.Title}</div>`).join('')+
    `<h3>全部事件 (${T.length})</h3>`+T.slice().sort((a,b)=>a.Ts-b.Ts).map(a=>`<div style="margin:3px 0;font-size:11px"><span style="color:var(--dim)">${fmt(a.Ts)} [${a.Kind}]</span> ${a.Title}</div>`).join('');
  drawTrend();
}
function drawTrend(){
  const svg=document.getElementById('trendSvg');
  const picks=tagIds.slice(0,6);
  const sel=S.filter(s=>picks.includes(s.TagId));
  if(!sel.length){svg.innerHTML='<text x="20" y="30" fill="#93a4b8">无原始样本</text>';return;}
  const vals=sel.map(s=>s.Value).filter(v=>Number.isFinite(v));
  const min=Math.min(...vals),max=Math.max(...vals),span=(max-min)||1;
  const x=t=>20+(t-M.WindowFromTs)/Math.max(1,M.WindowToTs-M.WindowFromTs)*860;
  const y=v=>200-(v-min)/span*170;
  let out='';
  for(const g of M.Gaps){const x1=x(g.FromTs),x2=x(g.ToTs);out+=`<rect x="${x1}" y="15" width="${Math.max(1,x2-x1)}" height="190" fill="#ff6b6b" fill-opacity="0.12"/>`;}
  const colors=['#4da3ff','#3ddc97','#f0a63a','#c792ea','#ff6b6b','#64d2ee'];
  picks.forEach((id,idx)=>{
    const pts=sel.filter(s=>s.TagId===id&&Number.isFinite(s.Value));
    if(pts.length>1) out+=`<polyline fill="none" stroke="${colors[idx%colors.length]}" stroke-width="1.6" points="${pts.map(p=>x(p.Ts)+','+y(p.Value)).join(' ')}"/>`;
  });
  out+=`<line x1="${x(cur)}" y1="15" x2="${x(cur)}" y2="205" stroke="#e6edf6" stroke-width="1.5"/>`;
  svg.innerHTML=out;
  document.getElementById('trendNote').textContent='显示前 '+picks.length+' 个测点（'+picks.map(i=>'#'+i).join(', ')+'）；红色阴影为显式缺口，折线仅连接真实原始采样点。';
}
function step(dir){
  if(!times.length)return;
  if(dir>0){const n=times.find(t=>t>cur);if(n!==undefined)cur=n;}
  else{const p=[...times].reverse().find(t=>t<cur);if(p!==undefined)cur=p;}
  render();
}
function stop(){playing=false;clearInterval(timer);document.getElementById('play').textContent='▶ 播放';}
document.getElementById('play').onclick=()=>{
  if(playing){stop();return;}
  if(cur>=M.WindowToTs)cur=M.WindowFromTs;
  playing=true;document.getElementById('play').textContent='⏸ 暂停';lastTick=performance.now();
  timer=setInterval(()=>{const now=performance.now();cur=Math.min(M.WindowToTs,cur+(now-lastTick)*speed);lastTick=now;render();if(cur>=M.WindowToTs)stop();},100);
};
document.getElementById('prev').onclick=()=>{stop();step(-1);};
document.getElementById('next').onclick=()=>{stop();step(1);};
seek.oninput=()=>{stop();cur=Number(seek.value);render();};
document.getElementById('speed').onchange=e=>{speed=Number(e.target.value);lastTick=performance.now();};
document.querySelectorAll('.tab').forEach(b=>b.onclick=()=>{
  document.querySelectorAll('.tab').forEach(x=>x.classList.remove('active'));b.classList.add('active');
  for(const t of ['frame','trend','report'])document.getElementById('tab-'+t).style.display=t===b.dataset.tab?'block':'none';
});
document.getElementById('reportText').textContent=D.report||'';
render();
</script></body></html>
""";
}
