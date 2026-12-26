#!/usr/bin/env python3
"""仅用于真实双机主备演练：向当前主机 runtime.db 注入一条未完成的 Running 控制命令。

该记录模拟“控制命令已落库/可能已送出，但主机在写回结果前退出”的现场情形。
注入后通过真实故障动作终止主机，接管的备机启动收口会把它转成 Unknown；
随后由演练工具调用 POST /api/ha/takeover-review/commands/{id}/verify 做人工核对，
并用同一命令号重放验证不会第二次执行。

不要在生产业务命令上使用本脚本；只在演练窗口内、对已备份且允许注入测试记录的站点执行。
"""

import argparse
import json
import sqlite3
import sys
import time
import uuid


def main() -> int:
    parser = argparse.ArgumentParser(description="注入一条用于 HA 演练的 Running 本机控制命令")
    parser.add_argument("--db", required=True, help="当前主机 runtime.db 路径")
    parser.add_argument("--command-id", required=True, help="演练命令 GUID")
    parser.add_argument("--device-id", required=True, type=int)
    parser.add_argument("--tag-id", required=True, type=int)
    parser.add_argument("--value", required=True, type=float)
    parser.add_argument("--user-id", required=True, type=int, help="演练工具登录用户的 UserId")
    parser.add_argument("--user-name", required=True, help="演练工具登录用户名")
    parser.add_argument("--idempotency-key", default=None)
    args = parser.parse_args()

    try:
        command_id = str(uuid.UUID(args.command_id))
    except ValueError:
        print(f"command-id 不是有效 GUID：{args.command_id}", file=sys.stderr)
        return 2
    if args.device_id <= 0 or args.tag_id <= 0:
        print("device-id 与 tag-id 必须为正整数", file=sys.stderr)
        return 2

    now_ms = int(time.time() * 1000)
    try:
        connection = sqlite3.connect(args.db, timeout=30)
        connection.execute("PRAGMA busy_timeout = 30000")
        with connection:
            exists = connection.execute(
                "SELECT 1 FROM sqlite_master WHERE type='table' AND name='LocalControlCommand'"
            ).fetchone()
            if not exists:
                print("runtime.db 中不存在 LocalControlCommand 表，请确认路径与数据库版本", file=sys.stderr)
                return 3
            duplicate = connection.execute(
                "SELECT 1 FROM LocalControlCommand WHERE Id = ?", (command_id,)
            ).fetchone()
            if duplicate:
                print(f"命令编号已存在，拒绝覆盖：{command_id}", file=sys.stderr)
                return 4
            connection.execute(
                """
                INSERT INTO LocalControlCommand
                    (Id, DeviceId, TagId, Value, UserId, UserName, IdempotencyKey,
                     PayloadType, Text, ContentHash, ExpectedDeviceState, InterlockSnapshot,
                     ExpireAt, State, Attempt, ResultJson, ErrorCode, ResultCode,
                     CorrelationId, CreatedTs, ExecutedAt, CompletedTs)
                VALUES (?, ?, ?, ?, ?, ?, ?, 'Number', NULL, NULL, NULL, NULL,
                        NULL, 'Running', 1, NULL, NULL, NULL, ?, ?, NULL, NULL)
                """,
                (
                    command_id,
                    args.device_id,
                    args.tag_id,
                    args.value,
                    args.user_id,
                    args.user_name,
                    args.idempotency_key,
                    command_id,
                    now_ms,
                ),
            )
        connection.close()
    except sqlite3.Error as error:
        print(f"写入演练 Running 命令失败：{error}", file=sys.stderr)
        return 5

    print(json.dumps({
        "commandId": command_id,
        "deviceId": args.device_id,
        "tagId": args.tag_id,
        "value": args.value,
        "userId": args.user_id,
        "userName": args.user_name,
        "state": "Running",
        "createdTs": now_ms,
        "note": "演练注入记录；不会触发设备写入，接管后应被收口为 Unknown"
    }, ensure_ascii=False, indent=2))
    return 0


if __name__ == "__main__":
    sys.exit(main())
