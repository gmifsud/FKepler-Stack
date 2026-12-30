---
title: Configuration keys
type: reference
status: descriptive
date: 2026-12-23
revision: ddec6bf
tags: [kepler, configuration, baseline]
---

# Configuration keys

Every key the Java stack reads: 204 in total. The table was generated from the `PropertiesUtils.get` and `PropertiesUtils.profile` calls in first-party code, then annotated by hand. Paths are relative to `src/main/java/com/kepler/`. The inline default in the code stays the authority.

## Sources, lowest to highest precedence

| # | Source | Default | Override |
|---|---|---|---|
| 1 | Default in code | Per key | |
| 2 | Configuration file | `classpath:kepler.conf` (not shipped) | `-Dconf=` |
| 3 | Version file | `classpath:kepler.version` | `-Dversion=` |
| 4 | Dynamic file | `classpath:kepler.dynamic` (shipped empty) | `-Ddynamic=` |
| 5 | JVM system properties | | `-D<key>=` |
| 6 | Spring `Environment`, if `boot/KeplerBoot.java` is registered | | |
| 7 | Runtime push through ZooKeeper | | |

- Keys and values are trimmed, and keys are lower-cased on load (`config/PropertiesUtils.java:113-121`). Lookups are not lower-cased.
- **An empty value is not "unset".** The default applies only when the key is absent (`config/PropertiesUtils.java:242-244`). An empty number throws, and `serverhost.sid=` gives an empty sid.
- A push is a merge, so it cannot remove a key. It is written to disk only with `-Dupdate=true` (`config/PropertiesUtils.java:52-57`).

## Reading the table

**Parsed as** is the overload the call selects, which sometimes differs from the field's type.

| Dyn | Meaning |
|---|---|
| `S` | Static: read once at class load. A push has no effect until restart |
| `C` | `@Config` callback: a push applies at once |
| `P` | Read at use time with a profile. A push applies at once, and `<profile>.<key>` works |
| `G` | Read at use time without a profile |
| `X` | Read at the next export, import or registration |
| `*` | Part of the behaviour is static: see the note |

`com.kepler.zookeeper.zkfactory.host` is the only key a node must set.

## Keys

| Area | Key | Parsed as | Default | Dyn | Declared | Live read / note |
|---|---|---|---|---|---|---|
| ack | `com.kepler.ack.impl.ackfuture.correct_actived` | boolean | false | S | `ack/impl/AckFuture.java:47` |  |
| ack | `com.kepler.ack.impl.ackfuture.timeout` | int | 60000 | P | `ack/impl/AckFuture.java:61` | AckFuture.java:171 |
| ack | `com.kepler.ack.impl.ackfuture.timeout_propagate` | boolean | false | P | `ack/impl/AckFuture.java:54` | AckFuture.java:175 |
| ack | `com.kepler.ack.impl.acktimeoutimpl.close` | boolean | true | S | `ack/impl/AckTimeOutImpl.java:29` |  |
| ack | `com.kepler.ack.impl.acktimeoutimpl.demotion` | int | 2147483647 | P | `ack/impl/AckTimeOutImpl.java:27` | AckTimeOutImpl.java:51; needs statustask.enabled to count above 1 |
| admin | `com.kepler.admin.period.interval` | int | 60000 | S | `admin/Period.java:19` |  |
| admin | `com.kepler.admin.status.impl.refreshtask.period` | int | 10000, max 15000 (no minimum) | S | `admin/status/impl/RefreshTask.java:18` |  |
| admin | `com.kepler.admin.status.impl.statusgc.max` | byte | 10 | S | `admin/status/impl/StatusGC.java:19` |  |
| admin | `com.kepler.admin.status.impl.statusmemory.max` | byte | 10 | S | `admin/status/impl/StatusMemory.java:18` |  |
| admin | `com.kepler.admin.status.impl.statustask.enabled` | boolean | false | S | `admin/status/impl/StatusTask.java:19` |  |
| admin | `com.kepler.admin.status.impl.statustask.period` | int | 45000, min 30000 | S | `admin/status/impl/StatusTask.java:24` |  |
| admin | `com.kepler.admin.status.impl.statusthread.max` | byte | 10 | S | `admin/status/impl/StatusThread.java:14` |  |
| admin | `com.kepler.admin.trace.impl.tracetask.enabled` | boolean | value of statustask.enabled (false) | P* | `admin/trace/impl/TraceTask.java:24` | cause recording: trace/impl/DefaultCauses.java:76,87; the send task itself is static (TraceTask.java:51) |
| admin | `com.kepler.admin.trace.impl.tracetask.period` | int | 45000, min 30000 | S | `admin/trace/impl/TraceTask.java:29` |  |
| admin | `com.kepler.admin.transfer.impl.defaultcollector.interval` | int | 60000 | S | `admin/transfer/impl/DefaultCollector.java:39` |  |
| admin | `com.kepler.admin.transfer.impl.defaultcollector.queue_size` | int | 2147483647 | S | `admin/transfer/impl/DefaultCollector.java:37` |  |
| admin | `com.kepler.admin.transfer.impl.defaulttransfer.freeze` | byte (field int) | 127 | S | `admin/transfer/impl/DefaultTransfer.java:20` |  |
| admin | `com.kepler.admin.transfer.impl.defaulttransfer.threshold` | int (field double) | 5 | S | `admin/transfer/impl/DefaultTransfer.java:25` |  |
| admin | `com.kepler.admin.transfer.impl.transfertask.enabled` | boolean | false | S | `admin/transfer/impl/TransferTask.java:20` |  |
| admin | `com.kepler.admin.transfer.impl.transfertask.period` | int | 10000, clamped 5000..15000 | S | `admin/transfer/impl/TransferTask.java:25` |  |
| cache | `com.kepler.cache.impl.defaultcontext.methods.<profile>` | String | (empty) | X | `cache/impl/DefaultContext.java:57` | profile arguments swapped; read on subscribe |
| config | `com.kepler.config.impl.defaultconfig.all` | boolean | true | S | `config/impl/DefaultConfig.java:35` |  |
| config | `com.kepler.config.parser.configparser4date.format` | String | `yyyy-MM-dd hh:mm:ss` | S | `config/parser/ConfigParser4Date.java:20` |  |
| config | `com.kepler.config.profile.enabled` | boolean | false | S | `config/Profile.java:19` |  |
| connection | `com.kepler.connection.codec.codecheader.codec` | enum | `FOUR` | S | `connection/codec/CodecHeader.java:20` |  |
| connection | `com.kepler.connection.codec.decoder.adjust` | double | 0.75 | S | `connection/codec/Decoder.java:20` |  |
| connection | `com.kepler.connection.codec.encoder.adjust` | double | 0.75 | S | `connection/codec/Encoder.java:50` |  |
| connection | `com.kepler.connection.codec.encoder.estimate` | boolean | true | S | `connection/codec/Encoder.java:40` |  |
| connection | `com.kepler.connection.codec.encoder.pooled` | boolean | true | S | `connection/codec/Encoder.java:45` |  |
| connection | `com.kepler.connection.http.tagfilter.key` | String | `_kepler.tag` | S | `connection/http/TagFilter.java:27` |  |
| connection | `com.kepler.connection.impl.defaultconnect.buffer_recv` | int | 2147483647 | S | `connection/impl/DefaultConnect.java:91` |  |
| connection | `com.kepler.connection.impl.defaultconnect.buffer_send` | int | 2147483647 | S | `connection/impl/DefaultConnect.java:89` |  |
| connection | `com.kepler.connection.impl.defaultconnect.establish_loop` | boolean | true | S | `connection/impl/DefaultConnect.java:101` |  |
| connection | `com.kepler.connection.impl.defaultconnect.establish_quiet` | boolean | false | S | `connection/impl/DefaultConnect.java:106` |  |
| connection | `com.kepler.connection.impl.defaultconnect.establish_thread` | int | 1 | S | `connection/impl/DefaultConnect.java:96` |  |
| connection | `com.kepler.connection.impl.defaultconnect.eventloop_decode` | boolean | false | S | `connection/impl/DefaultConnect.java:116` |  |
| connection | `com.kepler.connection.impl.defaultconnect.eventloop_shared` | boolean | true | S | `connection/impl/DefaultConnect.java:111` |  |
| connection | `com.kepler.connection.impl.defaultconnect.eventloop_thread` | int | cpus * 2 | S | `connection/impl/DefaultConnect.java:121` |  |
| connection | `com.kepler.connection.impl.defaultconnect.fragement` | int | 2147483647 | S | `connection/impl/DefaultConnect.java:84` |  |
| connection | `com.kepler.connection.impl.defaultconnect.idle_all` | short | 32767 | S | `connection/impl/DefaultConnect.java:134` |  |
| connection | `com.kepler.connection.impl.defaultconnect.idle_close` | boolean | true | S | `connection/impl/DefaultConnect.java:132` |  |
| connection | `com.kepler.connection.impl.defaultconnect.idle_read` | short | 32767 | S | `connection/impl/DefaultConnect.java:136` |  |
| connection | `com.kepler.connection.impl.defaultconnect.idle_write` | short | 32767 | S | `connection/impl/DefaultConnect.java:138` |  |
| connection | `com.kepler.connection.impl.defaultconnect.lock_field` | String | `sid` (or `host`) | S | `connection/impl/DefaultConnect.java:69` |  |
| connection | `com.kepler.connection.impl.defaultconnect.timeout` | int | 5000 | S | `connection/impl/DefaultConnect.java:74` |  |
| connection | `com.kepler.connection.impl.defaultconnect.wait_warn` | int | 50 | S | `connection/impl/DefaultConnect.java:79` |  |
| connection | `com.kepler.connection.impl.defaultconnect.write_water` | boolean | false | S | `connection/impl/DefaultConnect.java:126` |  |
| connection | `com.kepler.connection.impl.defaultconnect.write_water_high` | int | 65536 | S | `connection/impl/DefaultConnect.java:130` |  |
| connection | `com.kepler.connection.impl.defaultconnect.write_water_low` | int | 32768 | S | `connection/impl/DefaultConnect.java:128` |  |
| connection | `com.kepler.connection.impl.defaultconnects.delay` | int | 5000 | S | `connection/impl/DefaultConnects.java:25` |  |
| connection | `com.kepler.connection.impl.defaultconnects.interval` | int | 60000 | S | `connection/impl/DefaultConnects.java:23` |  |
| connection | `com.kepler.connection.impl.defaultserver.binding` | String | `0.0.0.0` | S | `connection/impl/DefaultServer.java:85` |  |
| connection | `com.kepler.connection.impl.defaultserver.buffer_recv` | int | 2147483647 | S | `connection/impl/DefaultServer.java:58` |  |
| connection | `com.kepler.connection.impl.defaultserver.buffer_send` | int | 2147483647 | S | `connection/impl/DefaultServer.java:56` |  |
| connection | `com.kepler.connection.impl.defaultserver.eventloop_child` | int | cpus * 2 | S | `connection/impl/DefaultServer.java:54` |  |
| connection | `com.kepler.connection.impl.defaultserver.eventloop_parent` | int | max(cpus / 2, 2) | S | `connection/impl/DefaultServer.java:52` |  |
| connection | `com.kepler.connection.impl.defaultserver.fragment` | int | 2147483647 | S | `connection/impl/DefaultServer.java:80` |  |
| connection | `com.kepler.connection.impl.defaultserver.idle_all` | short | 32767 | S | `connection/impl/DefaultServer.java:62` |  |
| connection | `com.kepler.connection.impl.defaultserver.idle_close` | boolean | true | S | `connection/impl/DefaultServer.java:60` |  |
| connection | `com.kepler.connection.impl.defaultserver.idle_read` | short | 32767 | S | `connection/impl/DefaultServer.java:64` |  |
| connection | `com.kepler.connection.impl.defaultserver.idle_write` | short | 32767 | S | `connection/impl/DefaultServer.java:66` |  |
| connection | `com.kepler.connection.impl.defaultserver.wait_warn` | int | 50 | S | `connection/impl/DefaultServer.java:90` |  |
| connection | `com.kepler.connection.impl.defaultserver.write_water` | boolean | false | S | `connection/impl/DefaultServer.java:75` |  |
| connection | `com.kepler.connection.impl.defaultserver.write_water_high` | int | 65536 | S | `connection/impl/DefaultServer.java:71` |  |
| connection | `com.kepler.connection.impl.defaultserver.write_water_low` | int | 32768 | S | `connection/impl/DefaultServer.java:73` |  |
| connection | `com.kepler.connection.impl.exceptionlistener.detail` | boolean | true | S | `connection/impl/ExceptionListener.java:22` |  |
| connection | `com.kepler.connection.impl.exceptionlistener.wait_warn` | int | 50 | S | `connection/impl/ExceptionListener.java:20` |  |
| connection | `com.kepler.connection.impl.resourcehandler.resources` | int | 2147483647 | G | `connection/impl/ResourceHandler.java:24` | ResourceHandler.java:31 (no profile) |
| connection | `com.kepler.connection.reject.addressreject.address` | String | (empty) | P | `connection/reject/AddressReject.java:23` | AddressReject.java:36 |
| connection | `com.kepler.connection.reject.defaultrejectcontext.enabled` | boolean | false | S | `connection/reject/DefaultRejectContext.java:29` |  |
| connection | `com.kepler.connection.reject.defaultrejectcontext.reject` | String | `default` | P | `connection/reject/DefaultRejectContext.java:34` | DefaultRejectContext.java:72 |
| connection | `com.kepler.connection.reject.servicereject.reject` | boolean | false | P | `connection/reject/ServiceReject.java:22` | ServiceReject.java:36 |
| core | `com.kepler.failure.remotefailures.disclose` | boolean | false | S | `failure/RemoteFailures.java:45` | exception to ERR-002 ([ADR 0005](adr/0005-callers-get-codes-not-exceptions.md)) |
| core | `com.kepler.keplerexception.stack_trace` | boolean | false | S | `KeplerException.java:12` |  |
| core | `com.kepler.keplergenericexception.filter` | String | `cause;message;stackTrace;suppressed;localizedMessage;` | S | `KeplerGenericException.java:35` |  |
| core | `com.kepler.keplergenericexception.stack` | boolean | false | S | `KeplerGenericException.java:37` | the text has no frames unless `remotefailures.disclose=true` |
| core | `kepler.version` | String | null (shipped file sets `${project.version}`, filtered at build) | S | `admin/status/impl/StatusStartup.java:111` | reported only |
| generic | `com.kepler.generic.reflect.analyse.impl.defaultanalyser.automatic` | boolean | false | S | `generic/reflect/analyse/impl/DefaultAnalyser.java:48` |  |
| generic | `com.kepler.generic.reflect.analyse.impl.defaultanalyser.enabled` | boolean | true | S | `generic/reflect/analyse/impl/DefaultAnalyser.java:53` |  |
| generic | `com.kepler.generic.reflect.convert.impl.dateconvertor.format` | String | `yyyy-MM-dd HH:mm:ss` | S | `generic/reflect/convert/impl/DateConvertor.java:20` |  |
| generic | `com.kepler.generic.reflect.impl.defaultdelegate.delegate` | String | `generic_reflect` | S | `generic/reflect/impl/DefaultDelegate.java:31` |  |
| generic | `com.kepler.generic.reflect.impl.defaultservice.automatic` | boolean | true | S | `generic/reflect/impl/DefaultService.java:34` |  |
| generic | `com.kepler.generic.reflect.impl.defaultservice.generic_serial` | boolean | false | S | `generic/reflect/impl/DefaultService.java:29` |  |
| header | `com.kepler.header.headers.enabled` | boolean | false | S | `header/Headers.java:22` |  |
| header | `com.kepler.header.impl.lazyheaders.capacity` | int | 1 | S | `header/impl/LazyHeaders.java:25` |  |
| header | `com.kepler.header.impl.tagprocessor.sort` | int | 2147483647 | S | `header/impl/TagProcessor.java:17` |  |
| header | `com.kepler.header.impl.tracecontext.log4j_mdc` | boolean | false | S | `header/impl/TraceContext.java:25` |  |
| header | `com.kepler.header.impl.traceprocessor.sort` | int | 2147483647 | S | `header/impl/TraceProcessor.java:19` |  |
| header | `com.kepler.header.impl.usercontext.key` | String | `user`; second read (`DEF`) default null | S | `header/impl/UserContext.java:18, :20` | default read uses the same key |
| host | `com.kepler.host.host.group` | String | env `USER`, else `unknow` | S | `host/Host.java:60` |  |
| host | `com.kepler.host.host.location` | String | (empty), lowercased | S | `host/Host.java:50` |  |
| host | `com.kepler.host.host.name` | String | `unknow` | S | `host/Host.java:45` |  |
| host | `com.kepler.host.host.priority` | int | 5, static default = min(10, v) | X | `host/Host.java:19` | on re-export: ZkContext.java:338; min(10) cap bypassed |
| host | `com.kepler.host.host.tag` | String | (empty) | P*/X | `host/Host.java:28` | request tag live: header/impl/TagProcessor.java:28; published tag only on re-export: ZkContext.java:338 |
| host | `com.kepler.host.host.tag_multi` | String | `,` | S | `host/Host.java:33` |  |
| host | `com.kepler.host.host.token` | String | random UUID per JVM | S | `host/Host.java:40` |  |
| host | `com.kepler.host.impl.defaulthostcontext.routing` | String | `default` (random) | P | `host/impl/DefaultHostContext.java:34` | DefaultHostContext.java:126 |
| host | `com.kepler.host.impl.serverhost.check` | boolean | true | S | `host/impl/ServerHost.java:47` |  |
| host | `com.kepler.host.impl.serverhost.interval` | int | 500 | S | `host/impl/ServerHost.java:42` |  |
| host | `com.kepler.host.impl.serverhost.pattern` | String | `.*` | S | `host/impl/ServerHost.java:57` |  |
| host | `com.kepler.host.impl.serverhost.policy` | enum | `V4` (`V6`, `ALL`) | S | `host/impl/ServerHost.java:67` |  |
| host | `com.kepler.host.impl.serverhost.port` | int | 9876 | S | `host/impl/ServerHost.java:32` |  |
| host | `com.kepler.host.impl.serverhost.range` | int | 1000 | S | `host/impl/ServerHost.java:37` |  |
| host | `com.kepler.host.impl.serverhost.sid` | String | random UUID per JVM | S | `host/impl/ServerHost.java:72` |  |
| host | `com.kepler.host.impl.serverhost.stable` | boolean | false | S | `host/impl/ServerHost.java:52` |  |
| host | `com.kepler.host.impl.serverhost.use_hostname` | boolean | false | S | `host/impl/ServerHost.java:62` |  |
| id | `com.kepler.id.impl.defaultidgenerators.generator` | String | `incr` | P | `id/impl/DefaultIDGenerators.java:24` | id/impl/DefaultIDGenerators.java:41 |
| id | `com.kepler.id.impl.guidgenerator.array` | String | `0123456789ABCDEF` | S | `id/impl/GuidGenerator.java:20` |  |
| invoker | `com.kepler.invoker.async.asynccomponent.warning` | boolean | false | S | `invoker/async/AsyncComponent.java:20` |  |
| invoker | `com.kepler.invoker.async.asyncinvoker.actived` | boolean | false | S | `invoker/async/AsyncInvoker.java:30` |  |
| invoker | `com.kepler.invoker.cache.cachedinvoker.actived` | boolean | false | S | `invoker/cache/CachedInvoker.java:20` |  |
| invoker | `com.kepler.invoker.forkjoin.impl.forkjoininvoker.actived` | boolean | false | S | `invoker/forkjoin/impl/ForkJoinInvoker.java:46` |  |
| invoker | `com.kepler.invoker.forkjoin.impl.forkjoininvoker.tags` | String | value of host.tag (empty) | P | `invoker/forkjoin/impl/ForkJoinInvoker.java:44` | ForkJoinInvoker.java:179; `;`-separated |
| invoker | `com.kepler.invoker.impl.actualinvoker.error_to_exception` | boolean | true | S | `invoker/impl/ActualInvoker.java:36` |  |
| invoker | `com.kepler.invoker.impl.actualinvoker.interval` | int | 500 | C | `invoker/impl/ActualInvoker.java:41` | ActualInvoker.java:81 |
| invoker | `com.kepler.invoker.impl.actualinvoker.local` | boolean | true | S | `invoker/impl/ActualInvoker.java:46` |  |
| invoker | `com.kepler.invoker.impl.actualinvoker.timeout` | int | 3000 | C | `invoker/impl/ActualInvoker.java:51` | ActualInvoker.java:86 |
| invoker | `com.kepler.invoker.impl.broadcastinvoker.actived` | boolean | false | S | `invoker/impl/BroadcastInvoker.java:36` |  |
| invoker | `com.kepler.invoker.impl.broadcastinvoker.cancel` | boolean | true | P | `invoker/impl/BroadcastInvoker.java:38` | BroadcastInvoker.java:142 |
| invoker | `com.kepler.invoker.impl.competeinvoker.actived` | boolean | false | S | `invoker/impl/CompeteInvoker.java:37` |  |
| invoker | `com.kepler.invoker.impl.competeinvoker.cancel` | boolean | true | P | `invoker/impl/CompeteInvoker.java:39` | CompeteInvoker.java:155 |
| invoker | `com.kepler.invoker.impl.competeinvoker.span` | int | `@Compete.span()` of the method | P | `invoker/impl/CompeteInvoker.java:138` |  |
| invoker | `com.kepler.invoker.impl.demoteinvoker.actived` | boolean | false | S | `invoker/impl/DemoteInvoker.java:26` |  |
| invoker | `com.kepler.invoker.impl.demoteinvoker.demote` | boolean | false | P | `invoker/impl/DemoteInvoker.java:28` | DemoteInvoker.java:51 |
| invoker | `com.kepler.invoker.impl.maininvoker.threshold` | int | 2147483647 | P | `invoker/impl/MainInvoker.java:35` | MainInvoker.java:97 |
| invoker | `com.kepler.invoker.impl.maininvoker.threshold_enabled` | boolean | false | P | `invoker/impl/MainInvoker.java:37` | MainInvoker.java:84 |
| main | `com.kepler.main.impl.start.demote_waiting` | int | 500 | G | `main/impl/Start.java:182` | read once, in the shutdown hook |
| main | `com.kepler.main.impl.startpid.conflict` | boolean | false | S | `main/impl/StartPID.java:35` |  |
| main | `com.kepler.main.impl.startpid.file` | String | `kepler` (then `_<pid>.pid`) | S | `main/impl/StartPID.java:30` |  |
| main | `com.kepler.main.impl.startpid.force` | boolean | false | S | `main/impl/StartPID.java:40` |  |
| method | `com.kepler.method.impl.actualmethods.matched` | int | 0 | S | `method/impl/ActualMethods.java:33` |  |
| mock | `com.kepler.mock.impl.defaultmockercontext.mock` | boolean | false | C+P | `mock/impl/DefaultMockerContext.java:31` | mock/impl/DefaultMockerContextConfig.java:21; DefaultMockerContext.java:58 |
| mock | `com.kepler.mock.impl.defaultmockerresponse.detail` | boolean | false | S | `mock/impl/DefaultMockerResponse.java:17` |  |
| protocol | `com.kepler.protocol.impl.jacksoninner.warn` | boolean | true | S | `protocol/impl/JacksonInner.java:25` |  |
| protocol | `com.kepler.protocol.impl.jacksoninnerlist.class` | String (class) | `java.util.ArrayList`; also read by JacksonInnerMap with default `java.util.HashMap` | S | `protocol/impl/JacksonInnerList.java:28, JacksonInnerMap.java:31` | one key for two types |
| protocol | `com.kepler.protocol.impl.jacksoninnermap.warn` | boolean | true | S | `protocol/impl/JacksonInnerMap.java:23` |  |
| protocol | `com.kepler.protocol.impl.jacksoninnerset.class` | String (class) | `java.util.HashSet` | S | `protocol/impl/JacksonInnerSet.java:28` |  |
| quality | `com.kepler.quality.impl.defaultquality.interval` | int | 60000 | S | `quality/impl/DefaultQuality.java:27` |  |
| quality | `com.kepler.quality.impl.defaultquality.queue_size` | short (field int) | 32767 | S | `quality/impl/DefaultQuality.java:25` |  |
| queue | `com.kepler.queue.impl.queueexecutorimpl.actived` | boolean | false | S | `queue/impl/QueueExecutorImpl.java:55` | test is inverted in executor(), QueueExecutorImpl.java:87 |
| queue | `com.kepler.queue.impl.queueexecutorimpl.core` | int | max(cpus * 2, 16) | X | `queue/impl/QueueExecutorImpl.java:37` | on export: QueueExecutorImpl.java:78 |
| queue | `com.kepler.queue.impl.queueexecutorimpl.keepalive` | int | 60000 | S | `queue/impl/QueueExecutorImpl.java:41` |  |
| queue | `com.kepler.queue.impl.queueexecutorimpl.max` | int | core * 2 | X | `queue/impl/QueueExecutorImpl.java:39` | on export: QueueExecutorImpl.java:79 |
| queue | `com.kepler.queue.impl.queueexecutorimpl.queue` | int | 50 | X | `queue/impl/QueueExecutorImpl.java:43` | on export: QueueExecutorImpl.java:77 |
| queue | `com.kepler.queue.impl.queueexecutorimpl.shutdown_interval` | int | 1000 | S | `queue/impl/QueueExecutorImpl.java:53` |  |
| queue | `com.kepler.queue.impl.queueexecutorimpl.shutdown_waiting` | boolean | false | S | `queue/impl/QueueExecutorImpl.java:48` |  |
| router | `com.kepler.router.filter.sid.sidfilter.enabled` | boolean | false | S | `router/filter/sid/SIDFilter.java:18` |  |
| router | `com.kepler.router.routing.loadbalance.location_enabled` | boolean | false | S | `router/routing/LoadBalance.java:21` |  |
| router | `com.kepler.router.routing.loadbalance.location_priority` | int | 0 | P | `router/routing/LoadBalance.java:28` | LoadBalance.java:48; live key is `...location_priority.<location>`; this bare key is only the static default |
| serial | `com.kepler.serial.hessian.hessian1serial.buffer` | int | 256 | S | `serial/hessian/Hessian1Serial.java:21` |  |
| serial | `com.kepler.serial.hessian.hessian2serial.buffer` | int | 256 | S | `serial/hessian/Hessian2Serial.java:20` |  |
| serial | `com.kepler.serial.impl.defaultserials.smart` | boolean | true | S | `serial/impl/DefaultSerials.java:18` |  |
| serial | `com.kepler.serial.jackson.jacksonserial.actived` | boolean | true | S | `serial/jackson/JacksonSerial.java:33` |  |
| serial | `com.kepler.serial.jackson.jacksonserial.buffer` | int | 256 | S | `serial/jackson/JacksonSerial.java:38` |  |
| serial | `com.kepler.serial.serialid.dynamic` | boolean | false | S | `serial/SerialID.java:25` |  |
| serial | `com.kepler.serial.serialid.serial` | String | `default` (Hessian 1) | P if dynamic | `serial/SerialID.java:20` | ImportedServiceFactory.java:153; static unless `serialid.dynamic=true` |
| service | `com.kepler.service.blocker.hostblocker.blocked_ip` | String | (empty) | S | `service/blocker/HostBlocker.java:22` |  |
| service | `com.kepler.service.exported.defaultcontext.conflict` | boolean | true | S | `service/exported/DefaultContext.java:34` |  |
| service | `com.kepler.service.exported.exporteddiscovery.alias_catalog` | String | (empty) | S | `service/exported/ExportedDiscovery.java:32` |  |
| service | `com.kepler.service.exported.exporteddiscovery.alias_version` | String | (empty) | S | `service/exported/ExportedDiscovery.java:30` |  |
| service | `com.kepler.service.impl.quietexceptions.warning` | boolean | false | S | `service/impl/QuietExceptions.java:35` |  |
| thread | `com.kepler.thread.threadfactory.core` | int | max(cpus * 2, 16) | C | `thread/ThreadFactory.java:19` | thread/ThreadFactoryConfig.java:36 |
| thread | `com.kepler.thread.threadfactory.keepalive` | int | 60000 | C | `thread/ThreadFactory.java:23` | thread/ThreadFactoryConfig.java:41 |
| thread | `com.kepler.thread.threadfactory.max` | int | core * 2 | C | `thread/ThreadFactory.java:21` | thread/ThreadFactoryConfig.java:31 |
| thread | `com.kepler.thread.threadfactory.pool` | String | `kepler` | S | `thread/ThreadFactory.java:27` |  |
| thread | `com.kepler.thread.threadfactory.queue` | int | 50 | S | `thread/ThreadFactory.java:25` |  |
| thread | `com.kepler.thread.threadfactory.shutdown_interval` | int | 1000 | S | `thread/ThreadFactory.java:37` |  |
| thread | `com.kepler.thread.threadfactory.shutdown_waiting` | boolean | false | S | `thread/ThreadFactory.java:32` |  |
| token | `com.kepler.token.impl.accesstokencontext.enabled` | boolean | false | S | `token/impl/AccessTokenContext.java:28` |  |
| token | `com.kepler.token.impl.accesstokencontext.token_header` | String | `token_header` | S | `token/impl/AccessTokenContext.java:33` |  |
| token | `com.kepler.token.impl.accesstokencontext.token_profile` | String | null | P | `token/impl/AccessTokenContext.java:26` | token/impl/AccessTokenContext.java:53,61 |
| token | `com.kepler.token.impl.connecttokencontext.enabled` | boolean | false | S | `token/impl/ConnectTokenContext.java:18` |  |
| trace | `com.kepler.trace.impl.defaultcauses.max` | int (via String) | 15, then max(v,30) = 30 | S | `trace/impl/DefaultCauses.java:27` |  |
| trace | `com.kepler.trace.trace.enabled` | boolean | false | P | `trace/Trace.java:16` | header/impl/TraceProcessor.java:34 |
| transaction | `com.kepler.transaction.impl.defaulttransaction.actived` | boolean | false | S | `transaction/impl/DefaultTransaction.java:59` |  |
| transaction | `com.kepler.transaction.impl.defaulttransaction.delay_interval` | int | 500 | S | `transaction/impl/DefaultTransaction.java:54` |  |
| transaction | `com.kepler.transaction.impl.defaulttransaction.delay_max` | int | 2147483647 | S | `transaction/impl/DefaultTransaction.java:49` |  |
| transaction | `com.kepler.transaction.impl.defaulttransaction.delay_times` | int | 2147483647 | S | `transaction/impl/DefaultTransaction.java:44` |  |
| transaction | `com.kepler.transaction.impl.defaulttransaction.interval_adjust` | int | 100 | S | `transaction/impl/DefaultTransaction.java:34` |  |
| transaction | `com.kepler.transaction.impl.defaulttransaction.interval_max` | int | 10 | S | `transaction/impl/DefaultTransaction.java:39` |  |
| transaction | `com.kepler.transaction.impl.defaulttransaction.thread` | int | 1 | S | `transaction/impl/DefaultTransaction.java:64` |  |
| transaction | `com.kepler.transaction.impl.filepersistent.buffer` | int | 500 | S | `transaction/impl/FilePersistent.java:41` |  |
| transaction | `com.kepler.transaction.impl.filepersistent.dir` | String | null | S | `transaction/impl/FilePersistent.java:46` |  |
| transaction | `com.kepler.transaction.impl.filepersistent.max` | int | 2147483647 | S | `transaction/impl/FilePersistent.java:36` |  |
| transaction | `com.kepler.transaction.impl.filepersistent.prefix` | String | `persistent_` | S | `transaction/impl/FilePersistent.java:31` |  |
| transaction | `com.kepler.transaction.impl.persistents.name` | String | `file` | S | `transaction/impl/Persistents.java:25` |  |
| zookeeper | `com.kepler.zookeeper.zkcontext.config` | String | `_configs` | S | `zookeeper/ZkContext.java:66` |  |
| zookeeper | `com.kepler.zookeeper.zkcontext.config_force` | boolean | false | S | `zookeeper/ZkContext.java:61` |  |
| zookeeper | `com.kepler.zookeeper.zkcontext.delay` | int | 30000 | S | `zookeeper/ZkContext.java:82` |  |
| zookeeper | `com.kepler.zookeeper.zkcontext.export` | boolean | true | X | `zookeeper/ZkContext.java:94` | on next export: ZkContext.java:333 |
| zookeeper | `com.kepler.zookeeper.zkcontext.import` | boolean | true | X | `zookeeper/ZkContext.java:101` | on next subscribe: ZkContext.java:296 |
| zookeeper | `com.kepler.zookeeper.zkcontext.interval` | int | 60000 | S | `zookeeper/ZkContext.java:80` |  |
| zookeeper | `com.kepler.zookeeper.zkcontext.refresh` | int (field long) | 10000 | S | `zookeeper/ZkContext.java:78` |  |
| zookeeper | `com.kepler.zookeeper.zkcontext.root` | String | `/kepler` | S | `zookeeper/ZkContext.java:87` |  |
| zookeeper | `com.kepler.zookeeper.zkcontext.status` | String | `_status` | S | `zookeeper/ZkContext.java:76` |  |
| zookeeper | `com.kepler.zookeeper.zkcontext.status_force` | boolean | false | S | `zookeeper/ZkContext.java:71` |  |
| zookeeper | `com.kepler.zookeeper.zkfactory.auth` | String | (empty) | S | `zookeeper/ZkFactory.java:24` |  |
| zookeeper | `com.kepler.zookeeper.zkfactory.host` | String | (empty) | S | `zookeeper/ZkFactory.java:22` |  |
| zookeeper | `com.kepler.zookeeper.zkfactory.retry_interval` | int | (int)(timeout_session * 1.5) = 180000 | S | `zookeeper/ZkFactory.java:34` |  |
| zookeeper | `com.kepler.zookeeper.zkfactory.retry_times` | int | 2147483647 | S | `zookeeper/ZkFactory.java:32` |  |
| zookeeper | `com.kepler.zookeeper.zkfactory.scheme` | String | `digest` | S | `zookeeper/ZkFactory.java:26` |  |
| zookeeper | `com.kepler.zookeeper.zkfactory.timeout_connect` | int | 120000 | S | `zookeeper/ZkFactory.java:30` |  |
| zookeeper | `com.kepler.zookeeper.zkfactory.timeout_session` | int | 120000 | S | `zookeeper/ZkFactory.java:28` |  |
| zookeeper | `com.kepler.zookeeper.zkfactoryconfig.reset` | int | unset; compared with an in-memory counter that starts at 0 | C | `zookeeper/ZkFactoryConfig.java:37` | forces a ZooKeeper reconnect |

## JVM system properties

These work only with `-D`. They are not configuration keys.

| Property | Read by |
|---|---|
| `conf`, `version`, `dynamic`, `backup`, `update` | `config/PropertiesUtils.java:37-57` |
| `com.kepler.main.prepare.class` | `main/Prepare.java:13` |
| `kepler.main`, `kepler.plugin.list`, `kepler.plugin.prefix`, `kepler.plugin.suffix` | `main/impl/Start.java:74-97` |
| `com.caucho.hessian.unsafe` | `com/caucho/hessian/io/UnsafeSerializer.java:556-559` |

The environment variable `USER` supplies the default for `host.group` (`host/Host.java:60`).
