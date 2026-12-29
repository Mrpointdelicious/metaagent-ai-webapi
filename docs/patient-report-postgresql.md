# 患者报告 PNG 存储切换指南（P0）

iReGo、iReTour、iReCog 和在线量表的单次、趋势报告共用此配置。医院运营报告、患者上传文件、聊天留档和记忆均维持原状。仅提交代码不会改变现有实例的存储位置。

## 读写行为

| 场景 | PostgreSQL 模式下的行为 |
| --- | --- |
| 首次生成 | 按原规则计算 `artifact_ref`。渲染完成后写入 `report.patient_report_artifact`，提交成功再返回链接。 |
| 重复生成 | 按主键只校验元数据，保留第一次成功提交的 PNG。可按需从同一模板取得可见文字。 |
| 生成时仅旧卷有图 | 保留原图字节并补入数据库，归属和原生成时间留空。不会根据本次请求认领旧图。 |
| 匿名读图 | 保留 `GET /api/ai/shared-reports/{artifactRef}/content`、图片格式和长期缓存。**持有完整链接的人仍可转发和查看图片。** |
| 历史回看 | 原消息及链接无需重写。带授权的 GET、聊天回看 POST 和旧签名链接仍使用原有校验。普通读图不会写库。 |
| 库中没有记录 | 只读查询 `StoragePath` 下同名 PNG。库中已有记录但不可读时，不再访问旧卷。 |
| 数据库异常 | 生成走既有失败响应，匿名读图及授权回看返回 503。禁止切回旧卷写入。 |

新图保存原始 PNG、字节数、SHA-256、模板版本和生成时的可信患者与机构范围。机构归属不完整时 `tenant_ids` 留空。P0 保持 `legacy_public` 和 `active`，不新增登录流程。表中不存原始训练明细、聊天文本、登录凭据或模型解读。

## 切换步骤

1. 由库管理员在目标 PostgreSQL 执行[建表脚本](../tools/sql/patient_report_artifact.sql)。服务不在启动时建表。以下示例使用已创建的运行角色 `report_app`。

   ```sql
   GRANT USAGE ON SCHEMA report TO report_app;
   GRANT SELECT, INSERT ON report.patient_report_artifact TO report_app;
   ```

2. 对患者报告目录执行[迁移工具](../tools/import_patient_reports.py)。仅导入原匿名共享目录的 PNG，不混入上传附件或医院运营报告。默认只盘点本地文件。写入和校验使用 Python 3、`psycopg[binary]>=3.1,<4` 以及 libpq 的 `PGHOST`、`PGPORT`、`PGDATABASE`、`PGUSER` 和受保护的密码文件。

   ```sh
   python tools/import_patient_reports.py /app/data/patient-reports
   python tools/import_patient_reports.py /app/data/patient-reports --apply
   python tools/import_patient_reports.py /app/data/patient-reports --verify
   ```

   默认上限为 5242880 字节。现场如有调整，传入同值的 `--max-bytes`。按原引用导入，逐张比较字节数和 SHA-256。重复执行不会覆盖已有数据，冲突或缺行校验失败会返回非零。旧图的 `patient_id` 和 `generated_at` 保留为空。可通过 `--pending-file` 导出归属待核清单，文件包含可访问图片的完整引用，应限制读取。

3. 暂停旧版本的报告生成，补跑 `--apply` 与 `--verify`，确认成功数、总字节与盘点一致且 `failed=0`。保留旧卷只读。不要同时运行写向两个存储的实例。

4. 使用完整的 AI_WebApi 发布产物，确保包含更新的 `AI_WebApi.Extensions.dll` 和 Npgsql 依赖。按照[环境配置示例](../.env.ai_webapi.example)设置以下项。保持原签名密钥、公开地址、模板版本和文件路径不变。

   ```dotenv
   IReGoTools__ReportImage__Mode=PostgreSQL
   ConnectionStrings__PatientReports=Host=<pg-host>;Database=<database>;Username=<runtime-role>;Password=<secret>
   IReGoTools__ReportImage__StoragePath=/app/data/patient-reports
   ```

   未指定模式时保留 `DurableFileSystem`。选择 PostgreSQL 但缺少连接串时启动失败。配置中没有 MetaAgent 工具预算项。

5. 启动后核查新生成报告的 `storage_mode=postgresql`、匿名链接、跨会话回看和旧授权失效行为。检查入库数量及大小时无需读取 PNG。

   ```sql
   SELECT access_mode, state, count(*) AS images, sum(size_bytes) AS bytes,
          count(*) FILTER (WHERE patient_id IS NULL) AS pending_owner
   FROM report.patient_report_artifact
   GROUP BY access_mode, state;
   ```

## 回退与本地验证

切换后若还没有新增图片，可恢复原模式及原卷写权限。已有新增图片时先停写，按原引用导出缺失的 PNG 并核对哈希，再回切，避免新消息的链接失效。保留 PostgreSQL 中的原记录。

本地集成测试需要预先建表的独立测试库。通过 `AI_WEBAPI_TEST_REPORT_POSTGRES` 指定其 Npgsql 连接串，执行 `dotnet test AI_WebApi.Tests/AI_WebApi.Tests.csproj`。该测试会插入合成记录，未配置时跳过数据库用例。
