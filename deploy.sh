#!/usr/bin/env bash
# 部署"聊天直接输出长期报告链接"版 WebApi，替换版本目录 history-replay-20261126-151920/
# 脚本与 aiwebapi-chat-longurl.tar.gz 放在 ai_webapi_scene/ 根目录，cd 到根目录执行：bash deploy.sh
# 本次改动：PatientV2ScopeFilter 把 image_url 改为 /api/ai/shared-reports/...（无 grant、不过期），
#           expires_at 置 null，避免 MetaAgent 判 5 分钟过期。
# 备份命名沿用线上习惯：版本目录内 <文件名>.bak.20261130b
set -euo pipefail

BASE_DIR="/home/program/AI_webapi/NEWAPI/ai_webapi_scene"
VERSION_DIR="history-replay-20261126-151920"
DEPLOY_DIR="${BASE_DIR}/${VERSION_DIR}"
PKG="${BASE_DIR}/aiwebapi-chat-longurl.tar.gz"
CONTAINER="ai_webapi_scene"
BEARER='${AI_WEBAPI_BEARER_TOKEN:-<replace-with-real-token>}'
STAMP="20261130b"
BACKUP_LOG="${DEPLOY_DIR}/.deploy-backup-${STAMP}.txt"

log() { echo "[deploy $(date '+%H:%M:%S')] $*"; }
fail() { echo "[deploy ERROR] $*" >&2; exit 1; }

[ -f "$PKG" ] || fail "找不到安装包 $PKG"
[ -d "$BASE_DIR" ] || fail "根目录不存在：$BASE_DIR"

# 目录名核对：若实际不存在，列出所有候选避免部署到错目录
if [ ! -d "$DEPLOY_DIR" ]; then
  echo "[deploy ERROR] 版本目录不存在：$DEPLOY_DIR" >&2
  echo "当前存在的 history-replay 目录：" >&2
  ls -d "${BASE_DIR}"/history-replay-* 2>/dev/null >&2 || true
  echo "请把脚本里的 VERSION_DIR 改为实际目录名后重试。" >&2
  exit 1
fi
cd "$DEPLOY_DIR"

# 0. 记录旧状态，便于回退
log "旧容器状态："
docker ps --format '{{.Names}}\t{{.Ports}}\t{{.Image}}' | grep -E "$CONTAINER|15043" || true

# 1. 备份旧 compose / env（卷不动，历史报告保留在外部卷里）
log "备份版本目录内旧 compose / env 到同目录 .bak.${STAMP}"
: > "$BACKUP_LOG"
for f in compose.yaml docker-compose.yaml .env.ai_webapi; do
  if [ -f "$f" ]; then
    cp -a "$f" "${f}.bak.${STAMP}" || fail "备份 $f 失败"
    echo "backup: $f -> ${f}.bak.${STAMP}" >> "$BACKUP_LOG"
    log "  已备份 $f"
  else
    echo "absent: $f" >> "$BACKUP_LOG"
    log "  原本不存在 $f（回退时会删除该文件）"
  fi
done

# 2. 停旧容器（container_name 固定，必须先停）
log "停止并移除旧容器 $CONTAINER"
docker stop "$CONTAINER" 2>/dev/null || true
docker rm "$CONTAINER" 2>/dev/null || true

# 3. 解压新代码到版本目录（compose 的 build.context:. 指向这里）
log "解压安装包到 $DEPLOY_DIR"
tar -xzf "$PKG" -C "$DEPLOY_DIR" || fail "解压失败"

# 3b. 安装包里带了本地 .env.ai_webapi，不能直接用。
#     优先恢复版本目录里原有 env；若版本目录原本没有，则复制根目录线上正在用的 env。
if [ -f ".env.ai_webapi.bak.${STAMP}" ]; then
  cp -a ".env.ai_webapi.bak.${STAMP}" .env.ai_webapi || fail "恢复版本目录原有 .env.ai_webapi 失败"
  log "已恢复版本目录原有 .env.ai_webapi"
elif [ -f "${BASE_DIR}/.env.ai_webapi" ]; then
  cp -a "${BASE_DIR}/.env.ai_webapi" .env.ai_webapi || fail "复制根目录 env 失败"
  log "版本目录原无 env，已从根目录复制线上 env"
else
  fail "版本目录与根目录均无 .env.ai_webapi，无法部署"
fi
# 3c. 老版本 MetaAgent（5080）不发 v2 token，必须关闭强制凭证校验，
#     否则所有患者查询都会命中 PATIENT_IDENTITY_PROOF_INVALID / 401。
if grep -q '^PatientAccess__RequireIdentityProof=true' .env.ai_webapi; then
  sed -i 's/^PatientAccess__RequireIdentityProof=true/PatientAccess__RequireIdentityProof=false/' .env.ai_webapi
  log "已把 PatientAccess__RequireIdentityProof 修正为 false（老版本免签链路必需）"
else
  log "PatientAccess__RequireIdentityProof 非 true，保持原值：$(grep '^PatientAccess__RequireIdentityProof=' .env.ai_webapi || echo 未设置)"
fi
chmod 600 .env.ai_webapi

ls -la | grep -E 'compose\.yaml|docker-compose\.yaml|Dockerfile|\.env\.ai_webapi' || fail "关键文件缺失"

# 4. 前置检查：网络与卷
log "检查网络与卷"
docker network inspect meta_net >/dev/null 2>&1 || fail "缺网络 meta_net，请先创建"
for v in ai_webapi_v2_ai_webapi_report_artifacts ai_webapi_v2_ai_webapi_hospital_report_artifacts; do
  docker volume inspect "$v" >/dev/null 2>&1 || fail "缺卷 $v（历史报告卷，请勿新建空卷替代）"
done

# 5. 校验 compose 并构建、启动
log "校验 compose 配置（docker compose 优先读 compose.yaml）"
docker compose config --quiet || fail "compose 配置校验失败"

# runtime 底座复用线上旧镜像（已含 chromium + 中文字体），跳过 apt-get，避免 USTC bullseye-security 404
BASE_IMAGE="ai_webapi:20261125-iretour-direct"
log "检查 runtime 底座镜像 $BASE_IMAGE"
docker image inspect "$BASE_IMAGE" >/dev/null 2>&1 || fail "缺底座镜像 $BASE_IMAGE（出图依赖其中的 chromium）"
docker run --rm "$BASE_IMAGE" test -x /usr/bin/chromium || fail "底座镜像内无 /usr/bin/chromium，无法复用；需改回 apt 安装并修复源"

log "构建镜像（复用底座，仅编译 .NET 源码 + 拉 NuGet，不跑 apt-get）"
docker compose build || fail "镜像构建失败"
log "启动容器"
docker compose up -d --force-recreate || fail "容器启动失败"
docker compose ps

# 6. 冒烟验证
log "等待服务就绪..."
sleep 8
echo "---- 身份解析（login_name 免签）----"
curl -s --max-time 15 http://192.168.8.160:15043/api/ai/patients/tools/resolve_patient_identity \
  -X POST -H "Content-Type: application/json" -H "Authorization: Bearer $BEARER" \
  -d '{"system_context":{"user":"168","patient_identity":{"type":"login_name","value":"0005gz"}},"data_scope":"all_tenants"}' | head -c 600 || true
echo
echo "---- 新功能：长期共享链接端点是否在线 ----"
# 用一个不存在的 ref 探测：端点在线会返回 404（HTTP 404）；若端点未部署则是 404 空响应由别的路由处理，
# 更可靠的是看 swagger/路由是否注册。这里用 404 vs 405 粗判，具体以日志与下面的 curl 为准。
curl -s -o /dev/null -w "shared-reports 探测 HTTP %{http_code}\n" --max-time 10 \
  "http://192.168.8.160:15043/api/ai/shared-reports/irego_scope_v2_0000000000000000000000000000000000000000000000000000000000000000/content" || true
echo "注：返回 404 表示端点已注册但图片不存在（正常）；返回 401/403 表示被旧鉴权拦截（异常）。"
echo "---- 端到端：生成报告，检查 image_url 是否为长期链接（不含 access_grant）----"
HISTORY=$(curl -s --max-time 20 http://192.168.8.160:15043/api/ai/patients/tools/get_irego_patient_history \
  -X POST -H "Content-Type: application/json" -H "Authorization: Bearer $BEARER" \
  -d '{"system_context":{"user":"168","patient_identity":{"type":"login_name","value":"0005gz"}},"data_scope":"all_tenants","page_number":1,"page_size":5}')
SESSION_REF=$(printf '%s' "$HISTORY" | grep -o '"session_ref"[[:space:]]*:[[:space:]]*"[^"]*"' | head -1 | sed 's/.*"\([^"]*\)"$/\1/')
if [ -n "${SESSION_REF:-}" ]; then
  ANALYSIS=$(curl -s --max-time 20 http://192.168.8.160:15043/api/ai/patients/tools/get_irego_session_analysis \
    -X POST -H "Content-Type: application/json" -H "Authorization: Bearer $BEARER" \
    -d "{\"system_context\":{\"user\":\"168\",\"patient_identity\":{\"type\":\"login_name\",\"value\":\"0005gz\"}},\"data_scope\":\"all_tenants\",\"selector\":\"session_ref\",\"session_ref\":\"$SESSION_REF\",\"detail_level\":\"standard\",\"quality_detail\":\"summary\"}")
  SNAPSHOT=$(printf '%s' "$ANALYSIS" | python3 -c 'import sys,json; d=json.load(sys.stdin); print(json.dumps((d.get("data") or {}).get("source_snapshot")))' 2>/dev/null || echo "null")
  if [ "$SNAPSHOT" != "null" ]; then
    REPORT=$(curl -s --max-time 30 http://192.168.8.160:15043/api/ai/patients/tools/generate_irego_single_session_report \
      -X POST -H "Content-Type: application/json" -H "Authorization: Bearer $BEARER" \
      -d "{\"system_context\":{\"user\":\"168\",\"patient_identity\":{\"type\":\"login_name\",\"value\":\"0005gz\"}},\"data_scope\":\"all_tenants\",\"session_ref\":\"$SESSION_REF\",\"expected_source_snapshot\":$SNAPSHOT}")
    printf '%s' "$REPORT" | python3 -c '
import sys,json
d=json.load(sys.stdin); data=d.get("data") or {}
url=data.get("image_url") or ""
print("   report status:", d.get("status"))
print("   image_url:", url)
print("   expires_at:", data.get("expires_at"))
print("   长期链接生效:" , "YES" if "/api/ai/shared-reports/" in url and "access_grant" not in url else "NO（仍是 5 分钟链接，检查 filter 是否部署成功）")
' 2>/dev/null || echo "   （python3 不可用，跳过报告的 image_url 解析）"
  else
    echo "   （分析未返回 source_snapshot，跳过报告生成验证）"
  fi
else
  echo "   （history 未取到 session_ref，跳过报告生成验证）"
fi
echo
log "最近日志："
docker compose logs --tail=30 ai_webapi_scene

echo "============================================================"
log "部署完成。若冒烟失败，执行以下回退："
echo "  cd $DEPLOY_DIR"
echo "  while read -r action file; do"
echo "    if [ \"\$action\" = backup ]; then cp -a \"\$file.bak.${STAMP}\" \"\$file\"; else rm -f \"\$file\"; fi"
echo "  done < $BACKUP_LOG"
echo "  docker stop $CONTAINER && docker rm $CONTAINER"
echo "  docker compose up -d --force-recreate"
echo "============================================================"
