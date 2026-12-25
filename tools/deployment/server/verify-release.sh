#!/usr/bin/env bash
# 发布包离线验签与完整性校验（仅依赖 bash / openssl / sha256sum / coreutils，不要求 Python 或 .NET）。
# 用法：verify-release.sh <发布目录> [--require-signature] [--public-key <pem>] [--product <name>] [--version <v>] [--commit <sha>]
# 亦支持环境变量 SCADA_REQUIRE_SIGNATURE=1、SCADA_PUBLIC_KEY=<pem>。
set -euo pipefail
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

die() { echo "错误：$*" >&2; exit 1; }
PKG="${1:-}"
[ -n "$PKG" ] || die "用法：verify-release.sh <发布目录> [--require-signature] [--public-key <pem>] [--product <name>] [--version <v>] [--commit <sha>]"
shift
[ -d "$PKG" ] || die "发布目录不存在：$PKG"
PKG="$(cd "$PKG" && pwd)"

REQUIRE_SIGNATURE="${SCADA_REQUIRE_SIGNATURE:-0}"
PUBLIC_KEY="${SCADA_PUBLIC_KEY:-}"
EXPECTED_PRODUCT=""
EXPECTED_VERSION=""
EXPECTED_COMMIT=""
while [ "$#" -gt 0 ]; do
  case "$1" in
    --require-signature) REQUIRE_SIGNATURE=1; shift ;;
    --public-key) PUBLIC_KEY="${2:?--public-key 需要路径}"; shift 2 ;;
    --product) EXPECTED_PRODUCT="${2:?--product 需要值}"; shift 2 ;;
    --version) EXPECTED_VERSION="${2:?--version 需要值}"; shift 2 ;;
    --commit) EXPECTED_COMMIT="${2:?--commit 需要值}"; shift 2 ;;
    *) die "无法识别的参数：$1" ;;
  esac
done

MANIFEST="$PKG/release-manifest.json"
[ -f "$MANIFEST" ] || die "缺少 release-manifest.json，拒绝安装"
for name in dependencies.json sbom.cdx.json sbom.spdx.json build-info.json release-notes.md checksums.txt migration-report.json SHA256SUMS.txt; do
  [ -f "$PKG/$name" ] || die "缺少发布元数据 $name，拒绝安装"
done
[ -z "$(find "$PKG" -type l -print -quit)" ] || die "发布包包含符号链接，拒绝安装"

field() { sed -n "s/^  \"$1\": \"\([^\"]*\)\".*$/\1/p" "$MANIFEST" | head -n 1; }
PRODUCT="$(field product)"; VERSION="$(field version)"; COMMIT="$(field commit)"; REVISION="$(field revision)"
ALGORITHM="$(field algorithm)"; DEP_FILE="$(field dependenciesFile)"
[ -n "$PRODUCT" ] || die "清单缺少 product"
[ -n "$VERSION" ] || die "清单缺少 version"
[[ "$COMMIT" =~ ^[0-9a-fA-F]{40}$ ]] || die "清单缺少有效的 40 位构建提交号 commit"
[ "$REVISION" = "$COMMIT" ] || die "revision 与 commit 不一致"
[ "$ALGORITHM" = "SHA256" ] || die "不支持的哈希算法：$ALGORITHM"
[ "$DEP_FILE" = "dependencies.json" ] || die "清单缺少依赖清单引用"
if [ -n "$EXPECTED_PRODUCT" ] && [ "$PRODUCT" != "$EXPECTED_PRODUCT" ]; then die "产品不匹配：期望 $EXPECTED_PRODUCT，实际 $PRODUCT"; fi
if [ -n "$EXPECTED_VERSION" ] && [ "$VERSION" != "$EXPECTED_VERSION" ]; then die "版本不匹配：期望 $EXPECTED_VERSION，实际 $VERSION"; fi
if [ -n "$EXPECTED_COMMIT" ] && [[ "${COMMIT,,}" != "${EXPECTED_COMMIT,,}" ]]; then die "提交号不匹配：期望 $EXPECTED_COMMIT，实际 $COMMIT"; fi

bi_field() { sed -n "s/^  \"$1\": \"\([^\"]*\)\".*$/\1/p" "$PKG/build-info.json" | head -n 1; }
BI_VERSION="$(bi_field version)"; BI_COMMIT="$(bi_field commit)"; BI_BUILD_TIME="$(bi_field buildTime)"
[ -n "$BI_VERSION" ] && [ -n "$BI_COMMIT" ] && [ -n "$BI_BUILD_TIME" ] || die "build-info.json 缺少 version/commit/buildTime，拒绝安装"
[ "$BI_VERSION" = "$VERSION" ] || die "build-info.json 版本 $BI_VERSION 与发布版本 $VERSION 不一致，拒绝安装"
[[ "${COMMIT,,}" == "${BI_COMMIT,,}"* ]] || die "build-info.json 提交 $BI_COMMIT 与发布提交 $COMMIT 不一致，拒绝安装"

SBOM_SHA="$(sha256sum "$PKG/sbom.cdx.json" | cut -d' ' -f1)"
MANIFEST_SBOM_SHA="$(sed -n 's/^    "sha256": "\([0-9a-f]\{64\}\)".*$/\1/p' "$MANIFEST" | head -n 1)"
[ "$SBOM_SHA" = "$MANIFEST_SBOM_SHA" ] || die "SBOM 摘要与清单不一致"

if [ "$REQUIRE_SIGNATURE" = "1" ]; then
  [ -n "$PUBLIC_KEY" ] || die "已要求签名校验，但未提供 SCADA_PUBLIC_KEY"
  [ -f "$PUBLIC_KEY" ] || die "验签公钥文件不存在：$PUBLIC_KEY"
  [ -f "$PKG/release-manifest.sig" ] || die "缺少 release-manifest.sig，拒绝安装"
  openssl dgst -sha256 -verify "$PUBLIC_KEY" \
    -signature <(base64 -d "$PKG/release-manifest.sig") "$MANIFEST" >/dev/null \
    || die "发布者签名验证失败或签名文件不是有效 Base64，拒绝安装"
fi

declare -A LISTED=()
FILES_SECTION="$(sed -n '/^  "files": {/,/^  }/p' "$MANIFEST")"
[ -n "$FILES_SECTION" ] || die "清单缺少 files 列表"
while IFS= read -r line; do
  [ -n "$line" ] || continue
  rel="${line% *}"; expected="${line##* }"
  case "$rel" in
    /*|*\\*|[A-Za-z]:*|..|../*|*/..|*/../*) die "清单包含非法路径：$rel" ;;
    release-manifest.json|release-manifest.sig|SHA256SUMS.txt|checksums.txt) die "清单不应包含元数据文件：$rel" ;;
  esac
  target="$PKG/$rel"
  [ -f "$target" ] || die "发布包缺少文件：$rel"
  if [ -L "$target" ]; then die "发布包包含符号链接：$rel"; fi
  actual="$(sha256sum "$target" | cut -d' ' -f1)"
  [ "$actual" = "$expected" ] || die "文件 SHA-256 不匹配：$rel"
  LISTED["$rel"]=1
done < <(printf '%s\n' "$FILES_SECTION" | sed -n 's/^    "\([^"]*\)": "\([0-9a-f]\{64\}\)".*$/\1 \2/p')
[ "${#LISTED[@]}" -gt 0 ] || die "清单 files 为空或格式无法识别"

while IFS= read -r -d '' path; do
  rel="${path#"$PKG"/}"
  case "$rel" in
    release-manifest.json|release-manifest.sig|SHA256SUMS.txt|checksums.txt) continue ;;
  esac
  [ -n "${LISTED[$rel]+x}" ] || die "发布包包含清单外文件：$rel"
done < <(find "$PKG" -type f -print0)

(cd "$PKG" && sha256sum -c --status SHA256SUMS.txt) || die "SHA256SUMS.txt 校验失败"
(cd "$PKG" && sha256sum -c --status checksums.txt) || die "checksums.txt 校验失败"

SIG_NOTE=""
if [ "$REQUIRE_SIGNATURE" = "1" ]; then SIG_NOTE="，签名有效"; fi
echo "发布包校验通过：$PRODUCT $VERSION @ ${COMMIT:0:12}（${#LISTED[@]} 个文件${SIG_NOTE}）"
