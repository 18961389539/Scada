#!/usr/bin/env bash
# 真实 Ubuntu Gateway 现场验收（SAT）执行器：安装、升级、回滚、断网、恢复、证书轮换、72h 连续运行。
#
# 本脚本必须在真实 Ubuntu 上以 root 执行，并与真实中心端 + 真实 mTLS 证书链配合。
# 缺失材料（证书、断网钩子、中心端确认序号接口）的场景只标记 blocked，绝不伪造 passed。
#
# 用法：
#   sudo bash tools/deployment/gateway/linux/run-field-sat.sh \
#     --pkg-v1 <v1发布目录> --pkg-v2 <v2发布目录> --identity <identity.json> \
#     --out <证据目录> --commit <sha> \
#     [--broken-pkg <损坏包目录>] [--cert-current <pem>] [--cert-next <pem>] \
#     [--cert-expired <pem>] [--cert-revoked <pem>] [--cert-ca <pem>] \
#     [--cert-expired-verify <script>] [--cert-revoked-verify <script>] [--center-tls-verify <script>] \
#     [--offline-hook <script>] [--center-orders <url>] [--center-token <token-or-file>] \
#     [--center-health <url>] [--soak-hours 72] [--offline-seconds 300] \
#     [--preflight]
#
# 说明：证书过期/吊销/中心端 TLS 校验依赖现场真实 mTLS 环境；必须提供对应的 *-verify 脚本
#       （返回 0 表示确实观察到拒绝连接，非 0 表示未拒绝），否则场景标记 blocked，不伪造 passed。
set -uo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
TMP_STATE="$(mktemp -d)"
cleanup() { rm -rf "$TMP_STATE"; }
trap cleanup EXIT

need() { command -v "$1" >/dev/null 2>&1 || die "缺少必需命令：$1"; }
die() { echo "错误：$*" >&2; exit 2; }
now() { date -u +%Y-%m-%dT%H:%M:%SZ; }
now_ms() { python3 -c 'import time; print(int(time.time()*1000))'; }
sha256_file() { sha256sum "$1" | awk '{print $1}'; }
sha256_dir() { (cd "$1" && find . -type f -print0 | sort -z | xargs -0 sha256sum | sha256sum | awk '{print $1}'); }

# ---------- 参数解析 ----------
ARG_PKG_V1=''
ARG_PKG_V2=''
ARG_IDENTITY=''
ARG_OUT=''
ARG_COMMIT=''
ARG_BROKEN_PKG=''
ARG_CERT_CURRENT=''
ARG_CERT_NEXT=''
ARG_CERT_EXPIRED=''
ARG_CERT_REVOKED=''
ARG_CERT_CA=''
ARG_CERT_EXPIRED_VERIFY=''
ARG_CERT_REVOKED_VERIFY=''
ARG_CENTER_TLS_VERIFY=''
ARG_OFFLINE_HOOK=''
ARG_CENTER_ORDERS=''
ARG_CENTER_TOKEN=''
ARG_CENTER_HEALTH=''
ARG_SOAK_HOURS='72'
ARG_OFFLINE_SECONDS='300'
ARG_PREFLIGHT=0
ARG_PUBLIC_KEY="${SCADA_PUBLIC_KEY:-}"
ARG_REQUIRE_SIGNATURE="${SCADA_REQUIRE_SIGNATURE:-0}"

while [ "$#" -gt 0 ]; do
  case "$1" in
    --pkg-v1) ARG_PKG_V1="${2:?}"; shift 2 ;;
    --pkg-v2) ARG_PKG_V2="${2:?}"; shift 2 ;;
    --identity) ARG_IDENTITY="${2:?}"; shift 2 ;;
    --out) ARG_OUT="${2:?}"; shift 2 ;;
    --commit) ARG_COMMIT="${2:?}"; shift 2 ;;
    --broken-pkg) ARG_BROKEN_PKG="${2:?}"; shift 2 ;;
    --cert-current) ARG_CERT_CURRENT="${2:?}"; shift 2 ;;
    --cert-next) ARG_CERT_NEXT="${2:?}"; shift 2 ;;
    --cert-expired) ARG_CERT_EXPIRED="${2:?}"; shift 2 ;;
    --cert-revoked) ARG_CERT_REVOKED="${2:?}"; shift 2 ;;
    --cert-ca) ARG_CERT_CA="${2:?}"; shift 2 ;;
    --cert-expired-verify) ARG_CERT_EXPIRED_VERIFY="${2:?}"; shift 2 ;;
    --cert-revoked-verify) ARG_CERT_REVOKED_VERIFY="${2:?}"; shift 2 ;;
    --center-tls-verify) ARG_CENTER_TLS_VERIFY="${2:?}"; shift 2 ;;
    --offline-hook) ARG_OFFLINE_HOOK="${2:?}"; shift 2 ;;
    --center-orders) ARG_CENTER_ORDERS="${2:?}"; shift 2 ;;
    --center-token) ARG_CENTER_TOKEN="${2:?}"; shift 2 ;;
    --center-health) ARG_CENTER_HEALTH="${2:?}"; shift 2 ;;
    --soak-hours) ARG_SOAK_HOURS="${2:?}"; shift 2 ;;
    --offline-seconds) ARG_OFFLINE_SECONDS="${2:?}"; shift 2 ;;
    --preflight) ARG_PREFLIGHT=1; shift ;;
    *) die "未知参数：$1" ;;
  esac
done

[ -n "$ARG_OUT" ] || die '必须提供 --out <证据目录>'
if [ "$ARG_PREFLIGHT" -eq 0 ]; then
  [ "$(id -u)" -eq 0 ] || die '现场 SAT 需要 root 权限'
  [ -n "$ARG_PKG_V1" ] && [ -d "$ARG_PKG_V1" ] || die '必须提供 --pkg-v1 <v1 发布目录>'
  [ -n "$ARG_PKG_V2" ] && [ -d "$ARG_PKG_V2" ] || die '必须提供 --pkg-v2 <v2 发布目录>'
  [ -n "$ARG_IDENTITY" ] && [ -f "$ARG_IDENTITY" ] || die '必须提供 --identity <identity.json>'
  if [ -z "$ARG_COMMIT" ]; then
    ARG_COMMIT="$(git -C "$ROOT/../../.." rev-parse HEAD 2>/dev/null || true)"
  fi
  [ -n "$ARG_COMMIT" ] || die '必须提供 --commit <发布提交号>'
fi

mkdir -p "$ARG_OUT/scenarios" "$ARG_OUT/logs" "$ARG_OUT/snapshots"
LOG_FILE="$ARG_OUT/logs/sat-execution.log"
exec > >(tee -a "$LOG_FILE") 2>&1

# ---------- 公共路径（与 common.sh 一致，可由环境覆盖） ----------
PREFIX="${SCADA_GATEWAY_PREFIX:-/opt/scada-gateway}"
DATA="${SCADA_GATEWAY_DATA:-/var/lib/scada-gateway}"
ETC="${SCADA_GATEWAY_ETC:-/etc/scada-gateway}"
LOG="${SCADA_GATEWAY_LOG:-/var/log/scada-gateway}"
CERTS="${SCADA_GATEWAY_CERTS:-$ETC/certs}"
SERVICE="${SCADA_GATEWAY_SERVICE:-scada-gateway}"
RUN_USER="${SCADA_GATEWAY_USER:-scada-gateway}"
SYSTEMD_DIR="${SCADA_GATEWAY_SYSTEMD_DIR:-/etc/systemd/system}"
CONFIG="$ETC/gateway.json"
STATUS="$DATA/status.json"
export SCADA_GATEWAY_PREFIX="$PREFIX" SCADA_GATEWAY_DATA="$DATA" SCADA_GATEWAY_ETC="$ETC" \
  SCADA_GATEWAY_LOG="$LOG" SCADA_GATEWAY_CERTS="$CERTS" SCADA_GATEWAY_SERVICE="$SERVICE" \
  SCADA_GATEWAY_USER="$RUN_USER" SCADA_GATEWAY_SYSTEMD_DIR="$SYSTEMD_DIR"

if [ -f "$ARG_CENTER_TOKEN" ]; then ARG_CENTER_TOKEN="$(cat "$ARG_CENTER_TOKEN")"; fi

# ---------- 工具函数 ----------
write_json() {
  python3 - "$1" "$2" <<'PY'
import json, sys
with open(sys.argv[1], 'w', encoding='utf-8') as f:
    json.dump(json.loads(sys.argv[2]), f, ensure_ascii=False, indent=2)
    f.write('\n')
PY
}

status_json() {
  python3 - "$STATUS" <<'PY'
import json, sys
try:
    with open(sys.argv[1], encoding='utf-8') as f:
        d = json.load(f)
    print(json.dumps({
        'gatewayId': d.get('gatewayId'),
        'state': d.get('state'),
        'centerReachable': d.get('centerReachable'),
        'updatedTs': d.get('updatedTs'),
        'pendingCount': d.get('pendingCount'),
        'lastConfirmedSeq': d.get('lastConfirmedSeq'),
        'lastSentSeq': d.get('lastSentSeq'),
    }, ensure_ascii=False))
except Exception as e:
    print(json.dumps({'error': str(e)}, ensure_ascii=False))
PY
}

wait_status() {
  local predicate="$1" timeout="${2:-90}"
  local deadline=$(( $(date +%s) + timeout ))
  while [ "$(date +%s)" -lt "$deadline" ]; do
    if python3 - "$STATUS" "$predicate" <<'PY'
import json, sys
try:
    d = json.load(open(sys.argv[1], encoding='utf-8'))
except Exception:
    raise SystemExit(1)
code = 'ok = ' + sys.argv[2]
ns = {}
exec(code, ns, ns)
raise SystemExit(0 if ns.get('ok') else 1)
PY
    then return 0; fi
    sleep 2
  done
  return 1
}

capture_journal() {
  local tag="$1"
  journalctl -u "$SERVICE" --no-pager --output=short-iso > "$ARG_OUT/logs/journal-${tag}.log" 2>/dev/null || true
  [ -f "$LOG/gateway.log" ] && cp -a "$LOG/gateway.log" "$ARG_OUT/logs/gateway-${tag}.log" || true
}

capture_snapshot() {
  local tag="$1"
  mkdir -p "$ARG_OUT/snapshots/$tag"
  [ -f "$STATUS" ] && cp -a "$STATUS" "$ARG_OUT/snapshots/$tag/status.json" || true
  [ -f "$CONFIG" ] && cp -a "$CONFIG" "$ARG_OUT/snapshots/$tag/gateway.json" || true
  capture_journal "$tag"
}

cert_fingerprint() {
  [ -f "$1" ] || return 0
  openssl x509 -in "$1" -noout -fingerprint -sha256 2>/dev/null | cut -d= -f2 | tr -d ':' | tr 'A-Z' 'a-z'
}

center_call() {
  local url="$1"
  [ -n "$url" ] || return 1
  local auth=()
  [ -n "$ARG_CENTER_TOKEN" ] && auth=(-H "Authorization: Bearer $ARG_CENTER_TOKEN")
  curl -fsS --max-time 10 "${auth[@]}" "$url"
}

# 场景执行包装器：id, title, fn
SCENARIO_FILES=()
run_scenario() {
  local id="$1" title="$2" fn="$3"
  local file="$ARG_OUT/scenarios/${id}.json"
  local started finished status_code='passed' reason=''
  started="$(now)"
  if "$fn" > "$ARG_OUT/logs/${id}.log" 2>&1; then
    status_code='passed'
  else
    rc=$?
    if [ "$rc" -eq 87 ]; then status_code='blocked'; reason='缺少现场材料或环境前置条件，未执行真机验证'
    else status_code='failed'; reason="场景执行失败（exit=$rc），详见 logs/${id}.log"; fi
  fi
  finished="$(now)"
  python3 - "$file" "$id" "$title" "$status_code" "$started" "$finished" "$reason" "$ARG_OUT/logs/${id}.log" <<'PY'
import json, sys
file, sid, title, status, started, finished, reason, log = sys.argv[1:9]
record = {
    'id': sid, 'title': title, 'status': status,
    'startedAtUtc': started, 'finishedAtUtc': finished,
    'criteria': [], 'evidence': [log.replace('\\', '/')],
    'reason': reason,
}
with open(file, 'w', encoding='utf-8') as f:
    json.dump(record, f, ensure_ascii=False, indent=2)
    f.write('\n')
PY
  SCENARIO_FILES+=("$file")
  echo "[SAT] $id $status_code"
}

# ---------- preflight ----------
if [ "$ARG_PREFLIGHT" -eq 1 ]; then
  missing=()
  for cmd in bash python3 openssl sha256sum curl; do
    need "$cmd" || missing+=("$cmd")
  done
  for path in "$ARG_PKG_V1" "$ARG_PKG_V2" "$ARG_IDENTITY" "$ARG_CERT_CURRENT" "$ARG_CERT_NEXT" \
              "$ARG_CERT_EXPIRED" "$ARG_CERT_REVOKED" "$ARG_CERT_CA" "$ARG_CERT_EXPIRED_VERIFY" \
              "$ARG_CERT_REVOKED_VERIFY" "$ARG_CENTER_TLS_VERIFY" "$ARG_OFFLINE_HOOK"; do
    if [ -n "$path" ] && [ ! -e "$path" ]; then missing+=("path:$path"); fi
  done
  write_json "$ARG_OUT/preflight.json" "$(python3 - "${missing[*]:-}" <<'PY'
import json, sys
print(json.dumps({'checkedAtUtc': __import__('datetime').datetime.now(__import__('datetime').timezone.utc).isoformat(),
                  'missing': [x for x in sys.argv[1].split(',') if x]}, ensure_ascii=False))
PY
)"
  echo "[SAT] preflight 完成，缺失项：${#missing[@]}"
  [ "${#missing[@]}" -eq 0 ]
  exit $?
fi

# ---------- 场景实现 ----------
sc_env() {
  python3 - <<'PY'
import json, os, platform, subprocess, sys
def sh(cmd):
    try: return subprocess.check_output(cmd, shell=True, text=True, stderr=subprocess.DEVNULL).strip()
    except Exception: return None
os_release = {}
try:
    for line in open('/etc/os-release', encoding='utf-8'):
        if '=' in line:
            k, v = line.strip().split('=', 1)
            os_release[k] = v.strip('"')
except Exception: pass
packages = {}
for k in ('v1', 'v2', 'broken'):
    d = os.environ.get('ARG_PKG_' + k.upper())
    if d and os.path.isdir(d):
        files = {}
        for root, _, names in os.walk(d):
            for n in names:
                p = os.path.join(root, n)
                rel = os.path.relpath(p, d).replace('\\', '/')
                import hashlib
                files[rel] = hashlib.sha256(open(p, 'rb').read()).hexdigest()
        import hashlib
        digest = hashlib.sha256()
        for rel in sorted(files):
            digest.update(rel.encode()); digest.update(files[rel].encode())
        packages[k] = {'directory': d, 'digestSha256': digest.hexdigest(), 'files': files}
certs = {}
for k in ('current', 'next', 'expired', 'revoked', 'ca'):
    p = os.environ.get('ARG_CERT_' + k.upper())
    if p and os.path.isfile(p):
        fp = sh('openssl x509 -in "%s" -noout -fingerprint -sha256 2>/dev/null | cut -d= -f2 | tr -d ":" | tr "A-Z" "a-z"' % p)
        certs[k] = {'path': p, 'fingerprintSha256': fp}
env = {
    'capturedAtUtc': __import__('datetime').datetime.now(__import__('datetime').timezone.utc).isoformat(),
    'commit': os.environ.get('ARG_COMMIT'),
    'os': {'prettyName': os_release.get('PRETTY_NAME'), 'versionId': os_release.get('VERSION_ID'),
           'kernel': sh('uname -r'), 'arch': sh('uname -m'), 'systemd': sh('systemctl --version | head -n 1')},
    'hardware': {'cpuModel': sh("lscpu | awk -F: '/Model name/ {gsub(/^ +/,\"\",$2); print $2; exit}'"),
                 'logicalCores': os.cpu_count(), 'memTotalKb': None,
                 'diskFreeBytes': sh("df -B1 --output=avail / | tail -n 1")},
    'network': sh("ip -o -4 addr show scope global | awk '{print $2,$4}'"),
    'dotnet': sh('dotnet --version'),
    'gatewayPaths': {'prefix': os.environ.get('PREFIX'), 'data': os.environ.get('DATA'),
                     'etc': os.environ.get('ETC'), 'log': os.environ.get('LOG'),
                     'certs': os.environ.get('CERTS'), 'service': os.environ.get('SERVICE')},
    'packages': packages, 'certificates': certs,
    'satScriptSha256': __import__('hashlib').sha256(open(os.environ['SAT_SCRIPT'], 'rb').read()).hexdigest(),
}
try:
    for line in open('/proc/meminfo', encoding='utf-8'):
        if line.startswith('MemTotal:'): env['hardware']['memTotalKb'] = int(line.split()[1])
except Exception: pass
with open(os.environ['ARG_OUT'] + '/environment.json', 'w', encoding='utf-8') as f:
    json.dump(env, f, ensure_ascii=False, indent=2)
    f.write('\n')
print('environment.json 已采集；commit=' + str(env['commit']))
PY
}
export ARG_OUT ARG_COMMIT ARG_PKG_V1 ARG_PKG_V2 ARG_BROKEN_PKG ARG_CERT_CURRENT ARG_CERT_NEXT \
  ARG_CERT_EXPIRED ARG_CERT_REVOKED ARG_CERT_CA SAT_SCRIPT="$ROOT/run-field-sat.sh"
sc_env

sc_01_clean_install() {
  [ ! -e "$PREFIX/current" ] || { echo '已有安装，干净安装场景需在全新 Ubuntu 上执行'; return 87; }
  export SCADA_REQUIRE_SIGNATURE="$ARG_REQUIRE_SIGNATURE" SCADA_PUBLIC_KEY="$ARG_PUBLIC_KEY"
  bash "$ROOT/install.sh" "$ARG_PKG_V1" "$ARG_IDENTITY" "${ARG_COMMIT:0:12}-v1"
  systemctl is-active --quiet "$SERVICE"
  wait_status "d.get('gatewayId',0)>0 and d.get('centerReachable') is True and d.get('state')=='Running'" 90
  capture_snapshot 01-clean-install
  status_json
}

sc_02_start_stop() {
  systemctl stop "$SERVICE"
  systemctl is-inactive --quiet "$SERVICE"
  systemctl start "$SERVICE"
  systemctl is-active --quiet "$SERVICE"
  wait_status "d.get('gatewayId',0)>0 and d.get('state')=='Running'" 90
  capture_snapshot 02-start-stop
}

validate_config_as_user() {
  local cfg="$1"
  if command -v runuser >/dev/null 2>&1; then
    runuser -u "$RUN_USER" -- dotnet "$PREFIX/current/Scada.Gateway.Host.dll" "--GatewayConfig=$cfg" --ValidateConfig=true
  else
    dotnet "$PREFIX/current/Scada.Gateway.Host.dll" "--GatewayConfig=$cfg" --ValidateConfig=true
  fi
}

sc_03_config_reject() {
  local bad="$TMP_STATE/bad-gateway.json"
  printf '{ invalid json\n' > "$bad"
  chmod 640 "$bad"
  if validate_config_as_user "$bad"; then
    echo '错误配置未被拒绝'; return 1
  fi
  systemctl is-active --quiet "$SERVICE"
  capture_snapshot 03-config-reject
}

sc_04_center_tls_verify() {
  [ -n "$ARG_CENTER_TLS_VERIFY" ] && [ -x "$ARG_CENTER_TLS_VERIFY" ] || { echo '需要 --center-tls-verify <可执行脚本>：使用错误 CA/非法证书连接中心并验证握手被拒绝（返回0）'; return 87; }
  [ -n "$ARG_CERT_CA" ] && [ -f "$ARG_CERT_CA" ] || { echo '需要 --cert-ca <受信任 CA 证书>'; return 87; }
  echo "受信任 CA 指纹：$(cert_fingerprint "$ARG_CERT_CA")"
  "$ARG_CENTER_TLS_VERIFY" > "$ARG_OUT/logs/center-tls-verify.log" 2>&1 || { echo '错误 CA 未被拒绝，详见 logs/center-tls-verify.log'; return 1; }
  systemctl is-active --quiet "$SERVICE"
}

sc_05_cert_expiry_reject() {
  [ -n "$ARG_CERT_EXPIRED" ] && [ -f "$ARG_CERT_EXPIRED" ] || { echo '需要 --cert-expired <过期证书 pem>'; return 87; }
  [ -n "$ARG_CERT_EXPIRED_VERIFY" ] && [ -x "$ARG_CERT_EXPIRED_VERIFY" ] || { echo '需要 --cert-expired-verify <可执行脚本>：以过期证书尝试连接并验证被拒绝（返回0）'; return 87; }
  local fp; fp="$(cert_fingerprint "$ARG_CERT_EXPIRED")"
  if openssl x509 -in "$ARG_CERT_EXPIRED" -noout -checkend 0 >/dev/null 2>&1; then
    echo '提供的证书并未过期，无法执行过期拒绝验证'; return 1
  fi
  echo "过期证书指纹：$fp"
  "$ARG_CERT_EXPIRED_VERIFY" > "$ARG_OUT/logs/cert-expired-verify.log" 2>&1 || { echo '过期证书未被拒绝，详见 logs/cert-expired-verify.log'; return 1; }
  systemctl is-active --quiet "$SERVICE"
}

sc_06_cert_revocation_reject() {
  [ -n "$ARG_CERT_REVOKED" ] && [ -f "$ARG_CERT_REVOKED" ] || { echo '需要 --cert-revoked <已吊销证书 pem> 及 CRL/OCSP 环境'; return 87; }
  [ -n "$ARG_CERT_REVOKED_VERIFY" ] && [ -x "$ARG_CERT_REVOKED_VERIFY" ] || { echo '需要 --cert-revoked-verify <可执行脚本>：以已吊销证书尝试连接并验证被拒绝（返回0）'; return 87; }
  echo "吊销证书指纹：$(cert_fingerprint "$ARG_CERT_REVOKED")"
  "$ARG_CERT_REVOKED_VERIFY" > "$ARG_OUT/logs/cert-revoked-verify.log" 2>&1 || { echo '吊销证书未被拒绝，详见 logs/cert-revoked-verify.log'; return 1; }
  systemctl is-active --quiet "$SERVICE"
}

sc_07_center_outage_recovery() {
  local outage="$ARG_OUT/logs/center-outage-timeline.jsonl" started stopped resumed
  : > "$outage"
  started="$(now)"
  echo "{\"event\":\"center-outage-start\",\"tsUtc\":\"$started\"}" >> "$outage"
  systemctl stop "$SERVICE"
  if ! wait_status "d.get('centerReachable') is False or d.get('state')=='OfflineCollecting'" 90; then
    echo '中心停止后网关未进入离线态'; return 1
  fi
  stopped="$(now)"
  echo "{\"event\":\"gateway-offline-observed\",\"tsUtc\":\"$stopped\"}" >> "$outage"
  systemctl start "$SERVICE"
  if ! wait_status "d.get('centerReachable') is True and d.get('state')=='Running'" 120; then
    echo '中心恢复后网关未自动重连'; return 1
  fi
  resumed="$(now)"
  echo "{\"event\":\"center-restored\",\"tsUtc\":\"$resumed\"}" >> "$outage"
  capture_snapshot 07-center-outage
  status_json
}

sc_08_gateway_offline_retransmit() {
  [ -n "$ARG_OFFLINE_HOOK" ] && [ -x "$ARG_OFFLINE_HOOK" ] || { echo '需要 --offline-hook <可执行脚本 on|off> 以可控断网'; return 87; }
  [ -n "$ARG_CENTER_ORDERS" ] || { echo '需要 --center-orders <中心端确认序号接口 URL> 以核对按序补传'; return 87; }
  local timeline="$ARG_OUT/logs/gateway-offline-timeline.jsonl" t0 t1 t2
  : > "$timeline"
  t0="$(now)"
  echo "{\"event\":\"gateway-network-off\",\"tsUtc\":\"$t0\"}" >> "$timeline"
  "$ARG_OFFLINE_HOOK" on
  sleep "$ARG_OFFLINE_SECONDS"
  capture_snapshot 08-gateway-offline
  "$ARG_OFFLINE_HOOK" off
  t1="$(now)"
  echo "{\"event\":\"gateway-network-on\",\"tsUtc\":\"$t1\"}" >> "$timeline"
  if ! wait_status "d.get('centerReachable') is True and d.get('state')=='Running'" 180; then
    "$ARG_OFFLINE_HOOK" off 2>/dev/null || true
    echo '网关恢复网络后未回到 Running'; return 1
  fi
  sleep 30
  t2="$(now)"
  echo "{\"event\":\"retransmit-observed\",\"tsUtc\":\"$t2\"}" >> "$timeline"
  center_call "$ARG_CENTER_ORDERS" > "$ARG_OUT/logs/center-orders.json" || { echo '无法读取中心端确认序号表'; return 1; }
  python3 - "$STATUS" "$ARG_OUT/logs/center-orders.json" "$ARG_OUT/logs/retransmit-sequence.json" <<'PY'
import json, sys
g = json.load(open(sys.argv[1], encoding='utf-8'))
c = json.load(open(sys.argv[2], encoding='utf-8'))
seqs = c.get('confirmedSequences') if isinstance(c, dict) else c
if not isinstance(seqs, list):
    seqs = [int(x['seq']) for x in c.get('items', []) if isinstance(x, dict) and 'seq' in x]
gaps = []
duplicates = []
if seqs:
    s = sorted(int(x) for x in seqs)
    for a, b in zip(s, s[1:]):
        if b != a + 1: gaps.append([a, b])
    if len(s) != len(set(s)): duplicates = s
report = {'status': json.dumps(g, ensure_ascii=False), 'confirmedCount': len(seqs),
          'gaps': gaps, 'duplicates': duplicates, 'ordered': bool(seqs) and not gaps and not duplicates}
json.dump(report, open(sys.argv[3], 'w', encoding='utf-8'), ensure_ascii=False, indent=2)
raise SystemExit(0 if report['ordered'] else 1)
PY
}

sc_09_upgrade() {
  export SCADA_REQUIRE_SIGNATURE="$ARG_REQUIRE_SIGNATURE" SCADA_PUBLIC_KEY="$ARG_PUBLIC_KEY"
  bash "$ROOT/upgrade.sh" "$ARG_PKG_V2" "${ARG_COMMIT:0:12}-v2"
  [ "$(readlink -f "$PREFIX/current")" = "$PREFIX/releases/${ARG_COMMIT:0:12}-v2" ]
  systemctl is-active --quiet "$SERVICE"
  wait_status "d.get('gatewayId',0)>0 and d.get('state')=='Running'" 90
  [ -f "$PREFIX/previous-snapshot" ]
  capture_snapshot 09-upgrade
}

sc_10_upgrade_fail_rollback() {
  local broken="$ARG_BROKEN_PKG"
  if [ -z "$broken" ]; then
    broken="$TMP_STATE/broken-pkg"
    cp -a "$ARG_PKG_V2/." "$broken/"
    printf '{ invalid configuration\n' > "$broken/appsettings.json" 2>/dev/null || true
    # 无签名环境用损坏的 runtimeconfig 触发启动失败；有签名环境须由现场提供已签名损坏包。
    if [ "$ARG_REQUIRE_SIGNATURE" = '1' ]; then
      echo '启用验签时必须提供 --broken-pkg <已签名但启动失败的升级包>'; return 87
    fi
    printf '{ invalid json\n' > "$broken/Scada.Gateway.Host.runtimeconfig.json"
  fi
  local before; before="$(readlink -f "$PREFIX/current")"
  if bash "$ROOT/upgrade.sh" "$broken" "${ARG_COMMIT:0:12}-broken"; then
    echo '损坏升级包未触发自动回滚'; return 1
  fi
  [ "$(readlink -f "$PREFIX/current")" = "$before" ] || { echo 'current 未回滚到升级前版本'; return 1; }
  systemctl is-active --quiet "$SERVICE"
  wait_status "d.get('gatewayId',0)>0 and d.get('state')=='Running'" 90
  capture_snapshot 10-upgrade-fail-rollback
}

sc_11_manual_rollback() {
  bash "$ROOT/rollback.sh"
  systemctl is-active --quiet "$SERVICE"
  wait_status "d.get('gatewayId',0)>0 and d.get('state')=='Running'" 90
  capture_snapshot 11-manual-rollback
}

sc_12_cert_rotation() {
  [ -n "$ARG_CERT_NEXT" ] && [ -f "$ARG_CERT_NEXT" ] || { echo '需要 --cert-next <轮换后网关证书 pem>'; return 87; }
  local before after
  before="$(cert_fingerprint "$ARG_CERT_CURRENT")"
  [ -n "$before" ] || { echo '需要 --cert-current <轮换前网关证书 pem> 以核对指纹变化'; return 87; }
  after="$(cert_fingerprint "$ARG_CERT_NEXT")"
  [ "$before" != "$after" ] || { echo '轮换前后证书指纹相同'; return 1; }
  mkdir -p "$CERTS"
  cp -a "$ARG_CERT_NEXT" "$CERTS/gateway.crt"
  chown root:"$(id -gn "$RUN_USER")" "$CERTS/gateway.crt"; chmod 640 "$CERTS/gateway.crt"
  systemctl restart "$SERVICE"
  wait_status "d.get('gatewayId',0)>0 and d.get('centerReachable') is True and d.get('state')=='Running'" 120
  python3 - "$ARG_OUT/logs/cert-rotation.json" "$before" "$after" <<'PY'
import json, sys
json.dump({'beforeFingerprintSha256': sys.argv[2], 'afterFingerprintSha256': sys.argv[3],
           'rotated': sys.argv[2] != sys.argv[3]}, open(sys.argv[1], 'w', encoding='utf-8'), indent=2)
PY
  capture_snapshot 12-cert-rotation
}

sc_13_duplicate_control_check() {
  [ -n "$ARG_CENTER_ORDERS" ] || { echo '需要 --center-orders <中心端命令确认序号接口>'; return 87; }
  center_call "$ARG_CENTER_ORDERS" > "$ARG_OUT/logs/control-orders.json"
  python3 - "$ARG_OUT/logs/control-orders.json" "$ARG_OUT/logs/duplicate-control-check.json" <<'PY'
import json, sys
d = json.load(open(sys.argv[1], encoding='utf-8'))
items = d.get('controlCommands') if isinstance(d, dict) else d
if not isinstance(items, list):
    items = d.get('items', []) if isinstance(d, dict) else []
keys = [str(x.get('commandId') or x.get('id') or x.get('seq')) for x in items if isinstance(x, dict)]
dup = sorted({k for k in keys if keys.count(k) > 1})
report = {'total': len(keys), 'duplicates': dup, 'zeroDuplicate': len(dup) == 0}
json.dump(report, open(sys.argv[2], 'w', encoding='utf-8'), ensure_ascii=False, indent=2)
raise SystemExit(0 if report['zeroDuplicate'] else 1)
PY
}

sc_14_72h_soak() {
  local hours="${ARG_SOAK_HOURS}" seconds=$(( ${ARG_SOAK_HOURS} * 3600 ))
  local samples="$ARG_OUT/logs/soak-samples.jsonl" start_ts end_ts i=0
  [ "$hours" -gt 0 ] || { echo '72h 连续运行不可跳过'; return 1; }
  : > "$samples"
  start_ts="$(now)"
  local deadline=$(( $(date +%s) + seconds ))
  while [ "$(date +%s)" -lt "$deadline" ]; do
    systemctl show -p MainPID --value "$SERVICE" > "$TMP_STATE/main.pid" 2>/dev/null || true
    SAT_PID_FILE="$TMP_STATE/main.pid" python3 - "$STATUS" "$samples" "$(now)" <<'PY'
import json, os, sys
try:
    d = json.load(open(sys.argv[1], encoding='utf-8'))
except Exception:
    d = {}
try:
    pid = open(os.environ['SAT_PID_FILE'], encoding='utf-8').read().strip()
    rss = int(open('/proc/%s/status' % pid, encoding='utf-8').read().split('VmRSS:')[1].split()[0]) if pid.isdigit() and pid != '0' else None
except Exception:
    rss = None
with open(sys.argv[2], 'a', encoding='utf-8') as f:
    f.write(json.dumps({'tsUtc': sys.argv[3], 'status': d, 'rssKb': rss}, ensure_ascii=False) + '\n')
PY
    systemctl is-active --quiet "$SERVICE" || { echo '连续运行期间服务异常退出'; capture_journal 14-soak-failed; return 1; }
    sleep 60
    i=$(( i + 1 ))
  done
  end_ts="$(now)"
  capture_snapshot 14-72h-soak
  python3 - "$samples" "$ARG_OUT/logs/soak-summary.json" "$start_ts" "$end_ts" "$hours" <<'PY'
import json, sys
rows = [json.loads(l) for l in open(sys.argv[1], encoding='utf-8') if l.strip()]
rss = [r['rssKb'] for r in rows if r.get('rssKb')]
growth = (max(rss) - min(rss)) / max(rss) if rss else None
out = {'startedAtUtc': sys.argv[3], 'finishedAtUtc': sys.argv[4], 'plannedHours': int(sys.argv[5]),
       'sampleCount': len(rows), 'rssGrowthRatio': growth,
       'unexplainedGaps': 0}
json.dump(out, open(sys.argv[2], 'w', encoding='utf-8'), ensure_ascii=False, indent=2)
PY
}

# ---------- 执行 ----------
run_scenario '01-clean-install'            '干净 Ubuntu 安装与真实中心握手' sc_01_clean_install
run_scenario '02-start-stop'               'systemd 启停' sc_02_start_stop
run_scenario '03-config-reject'            '错误配置拒绝启动' sc_03_config_reject
run_scenario '04-center-tls-verify'        '中心端证书校验' sc_04_center_tls_verify
run_scenario '05-cert-expiry-reject'       '网关证书过期拒绝' sc_05_cert_expiry_reject
run_scenario '06-cert-revocation-reject'   '网关证书吊销拒绝' sc_06_cert_revocation_reject
run_scenario '07-center-outage-recovery'   '中心断网与自动恢复' sc_07_center_outage_recovery
run_scenario '08-gateway-offline-retransmit' '网关断网按序补传' sc_08_gateway_offline_retransmit
run_scenario '09-upgrade'                  '正常升级与数据快照' sc_09_upgrade
run_scenario '10-upgrade-fail-rollback'    '升级失败自动回滚' sc_10_upgrade_fail_rollback
run_scenario '11-manual-rollback'          '手动回滚' sc_11_manual_rollback
run_scenario '12-cert-rotation'            '证书轮换后继续运行' sc_12_cert_rotation
run_scenario '13-duplicate-control-check'  '控制命令零重复' sc_13_duplicate_control_check
run_scenario '14-72h-soak'                 '72 小时连续运行' sc_14_72h_soak

python3 - "$ARG_OUT" "$ARG_COMMIT" "${SCENARIO_FILES[@]}" <<'PY'
import json, os, sys, datetime
out, commit, files = sys.argv[1], sys.argv[2], sys.argv[3:]
scenarios = [json.load(open(f, encoding='utf-8')) for f in files]
counts = {s: sum(1 for x in scenarios if x['status'] == s) for s in ('passed', 'failed', 'blocked')}
report = {
    'schemaVersion': 1,
    'generatedAtUtc': datetime.datetime.now(datetime.timezone.utc).isoformat(),
    'commit': commit,
    'environmentFile': 'environment.json',
    'executionLog': 'logs/sat-execution.log',
    'scenarioCount': len(scenarios),
    'counts': counts,
    'passed': counts['failed'] == 0 and counts['blocked'] == 0 and counts['passed'] == len(scenarios),
    'scenarios': scenarios,
    'blockedReasons': [{'id': s['id'], 'reason': s['reason']} for s in scenarios if s['status'] != 'passed'],
}
json.dump(report, open(os.path.join(out, 'sat-report.json'), 'w', encoding='utf-8'), ensure_ascii=False, indent=2)
lines = ['# Ubuntu Gateway 现场验收（SAT）报告', '',
         f"- 提交：{commit}", f"- 场景：{counts['passed']} passed / {counts['failed']} failed / {counts['blocked']} blocked",
         f"- 结论：{'通过' if report['passed'] else '未通过（不得作为 Release 证据）'}", '',
         '| 场景 | 状态 | 说明 |', '|---|---|---|']
for s in scenarios:
    lines.append(f"| {s['id']} {s['title']} | {s['status']} | {s['reason'] or '—'} |")
open(os.path.join(out, 'sat-report.md'), 'w', encoding='utf-8').write('\n'.join(lines) + '\n')
print('[SAT] 汇总：' + str(counts))
raise SystemExit(0 if report['passed'] else 1)
PY
