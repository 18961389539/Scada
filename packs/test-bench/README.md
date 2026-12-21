# 测试台非标设备资源包

`packs/test-bench` 是从 `packs/pump-station` 复制扩展出的首个非标设备模板包，面向测试台工位：

- 对象模板：`测试台设备`（v1）——设备状态、节拍、真空度、流量、判定、故障码、序列号 7 路信号，3 条默认报警，1 张设备面板。
- 演示画面：`测试台示例画面` 与图库符号 `test-bench-symbol`。
- 随包附件：模拟点表、演示画面 JSON、报警触发脚本说明、自检清单。

## 打包与校验

```powershell
python tools/industry-pack/build.py packs/test-bench
```

工具会读取 `manifest.json` 与 `payload.json`，把 `attachments` 中列出的文件内容与 SHA-256 写入清单，并生成 `test-bench-1.0.0.scadapack`。`--verify` 只做来源、版本、附件与载荷校验，不写文件。

模板默认值在 `payload.json` 的模板文档中；现场覆盖值保存在实例自己的测点/报警规则中。升级预览会把基线、现场值和新模板值并列成冲突，需显式选择 `keepLocal` 或 `useTemplate`。