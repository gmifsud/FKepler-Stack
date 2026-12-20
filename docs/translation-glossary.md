---
title: Chinese-to-English translation glossary
type: reference
date: 2026-12-20
tags: [translation, glossary, kepler]
---

# Chinese-to-English translation glossary

British English spelling throughout (serialise, initialise, behaviour, favour, synchronise, cancelled).

| Chinese | English | Note |
|---|---|---|
| 服务 | service | |
| 服务提供者 / 服务调用者 | service provider / service consumer | |
| 注册中心 | registry | |
| 发布 / 已发布服务 | export / exported services | matches `service.exported` package |
| 重新发布 | re-export | |
| 注销 / 注销已发布服务 | unregister / unregister exported services | |
| 卸载 / 已卸载服务 | uninstall / uninstalled services | |
| 导入 / 引用 | import / imported service | matches `service.imported` |
| 强依赖 | hard dependency | |
| 节点 | node (ZooKeeper znode → "ZK node") | |
| 黏包 / 粘包 | frame (TCP framing) | "最大黏包长度" → "maximum frame length" |
| 编码器 / 解码器 | encoder / decoder | |
| 通道 | channel | Netty channel |
| 写入水位 | write watermark | Netty high/low watermark |
| 序列化 / 序列化策略 | serialisation / serialisation strategy | |
| 协商 | negotiation | |
| 负载策略 / 负载均衡 | load-balancing strategy / load balancing | |
| 路由 | routing / router | |
| 限流 | throttling | |
| 降级 | degradation (fallback) | |
| 阻断 | block / blocker | matches `service.blocker` |
| 静默异常 | quiet exception | matches `QuietExceptions` |
| 预热 | warm-up | |
| 优先级 | priority | |
| 标签 / 分组 | tag / group | |
| 主机 / 本地主机 / 远程主机 | host / local host / remote host | |
| 上下文 | context | |
| 回调 | callback | |
| 代理 / 代理执行 | proxy / proxied invocation | |
| 快照 | snapshot | |
| 内置 | built-in | |
| 周期 | period / cycle | |
| 扩展信息 | extension info | |
| 运行时 | runtime | |
| 预期类型 | expected type | |
| 转换器 / 转换为包装 | converter / convert to wrapper (boxed) type | |
| 分析器 | analyser | |
| 事务 | transaction | |
| 持久化 | persistence | |
| 确认 (ACK) | ACK / acknowledgement | |
| 超时 | timeout | |
| 重连 | reconnect | |
| 重试间隔 | retry interval | |
| 释放资源 | release resources | |
| 获取 | get / obtain (prefer "Get" in Javadoc summaries) | |
| 如果为 X | if X | |
| 常规构造 | standard constructor | |
| 避免创建无用对象 | avoid allocating unnecessary objects | |
| 流控 | flow control | invoker throttling gate |
| 熔断 | circuit breaking | `ack/impl/AckTimeOutImpl.java` |
| 偏好 | profile | matches `config/Profile.java` |
| 降级 (numeric) | demotion (narrowing) | Hessian Byte/Short/Float narrowing |
| 协商 (usage notes) | by convention | `host/impl/DefaultHostContext.java`, `thread/FutureDelegate.java` |

## Conventions applied (2026-12-20 translation)

- Translation was line-for-line: every file kept its line count, so `file:line` citations made before the translation remain valid.
- Only comment text changed. A lexer that respects string and char literals stripped comments from `.java` files and confirmed the remaining code is byte-identical to the original. XML was checked the same way after stripping `<!-- -->` comments, and `kepler.readme` after dropping `#` lines.
- Dates are written in ISO 8601 form, for example `@author kim 2015-07-08`.
- Existing English typos inside comments are preserved: `FactryBean`, `Pakcage`, `Servce`, `@reurn`, `@parma acutal`, `NoSucheMethod`, `unknow`.
- Chinese author names are romanised to match other occurrences, for example 张皆浩 → `zhangjiehao`.
- Git history (commit messages) is unchanged. Rewriting it would need a force-push.
