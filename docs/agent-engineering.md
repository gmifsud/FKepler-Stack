---
title: Project workflow guide
type: context-map
date: 2026-12-20
revision: 3633dde
adoption_approach: baseline
workflow_selection: default
tags: [agent-engineering, context-map, kepler]
---

# Project workflow guide

**Scope:** this repository, a single Maven module (`com.kepler:kepler-all`).
**Purpose:** find the current project authorities. This map grants no execution or publication permissions. It does not show that any check passes.

## Source map

| Concern | Read when | Authoritative source |
|---|---|---|
| Instructions | Every task | [AGENTS.md](../AGENTS.md) |
| Engineering standards | Any change under the paths in its *When to read* table. Preserve rule IDs. | [standards.md](standards.md) |
| Known defects and security posture | Before changing `connection`, `ack`, `serial`, `token`, `zookeeper` or `transaction` | [audits/2026-12-20-backend-audit.md](audits/2026-12-20-backend-audit.md) |
| Architecture | Changing module boundaries, wiring or the invocation path | [architecture.md](architecture.md) (descriptive, not normative) |
| Decisions | Significant trade-offs, and exceptions to standards | [adr/README.md](adr/README.md) |
| Configuration keys and defaults | Reading or changing any `PropertiesUtils.get(...)` key | The code's inline defaults. [`kepler.readme`](../src/main/resources/kepler.readme) is a hand-maintained catalogue that matches the code as of 2026-12-20; see [architecture.md § Configuration model](architecture.md#configuration-model) |
| Full key reference | Looking up a key's default, type or whether a push applies | [configuration-keys.md](configuration-keys.md), generated from the code at `ddec6bf` |
| Spring wiring | Adding or replacing an extension point | [`kepler-server.xml`](../src/main/resources/kepler-server.xml) → [`kepler-core.xml`](../src/main/resources/kepler-core.xml) → `kepler-<area>.xml` |
| Comment and code discrepancies | When a comment's claim matters to the change | [architecture.md § Comments that contradict the code](architecture.md#comments-that-contradict-the-code) |
| Vocabulary | Writing comments or docs | [translation-glossary.md](translation-glossary.md) |
| README diagrams | Changing [README.md](../README.md) figures | [`images/gen_svgs.py`](images/gen_svgs.py) generates `images/*.svg`. Edit the generator, run `python3 docs/images/gen_svgs.py docs/images` (cwd: repository root), and commit both. |
| Dependencies and build | Identifying versions; cwd: repository root | [`pom.xml`](../pom.xml). Its lifecycle is the command catalogue for the Java stack; [`ci.yml`](../.github/workflows/ci.yml) runs it on JDK 8 and 17, and all tests of the port, for every pull request and on `master`. The port has its own: [`dotnet/README.md`](../dotnet/README.md). JDK support and runtime flags: [build-and-run.md](build-and-run.md). |
| Vendored third-party code | Before editing `src/main/java/com/kepler/com/caucho/**` or `.../org/apache/**` | No owner is documented. These are repackaged forks; treat them as third-party. |
| Tests | Any behavioural change | [testing.md](testing.md): `mvn -B verify` runs the codec and ACK-path suites. Its catalogue owns test IDs. The server pipeline and ZooKeeper registry have no tests yet (P3, partial). |
| .NET port | Any work on the port | [dotnet-port/spec.md](dotnet-port/spec.md) (PRD, S0 to S9 built). Code, build and tests: [`dotnet/README.md`](../dotnet/README.md), with its [context briefing](dotnet-port/context-briefing.md), [parity matrix](dotnet-port/parity-matrix.md), [wire contract](dotnet-port/wire-contract.md), [performance](dotnet-port/performance.md), [M1 notes](dotnet-port/m1.md) and the plans for [S7 and S5](dotnet-port/plan-s7-s5.md), for [S6](dotnet-port/plan-s6.md), for [S8](dotnet-port/plan-s8.md), for [S9](dotnet-port/plan-s9.md) and for the [pilot](dotnet-port/plan-pilot.md) |
| Requirements and tracker | Planning | **Not established** (D3), except for the .NET port |
| Commit, branch and PR conventions | Publishing | **Not established** (D3) |
| Environment | Running the framework | A ZooKeeper ensemble is required. Configuration comes from `classpath:kepler.conf` (override with `-Dconf`), which is not shipped. [build-and-run.md](build-and-run.md#run-a-provider-and-a-consumer) runs a provider and a consumer with an in-process ZooKeeper. |

## Workflow routing (active)

| Requested outcome | Skill |
|---|---|
| Project setup or refresh | `setup-project` |
| Plan only | `plan-change` |
| Full implementation workflow | `deliver-change` |
| Implement an accepted slice only | `implement-change` |
| Verify only | `verify-change` |
| Analyse a change | `review-change` |
| Review a GitHub PR | `review-pr`, preserving report-only or feedback permissions |
| Correct review findings | `remediate-findings` |
| Authorised commit, push or draft PR | `publish-change` |

Routing is guidance for agents. It does not authorise test execution during review, PR comments, commits, pushes, approval, merge or deployment beyond the task's own authority.

## Documentation baseline coverage

| Topic | Coverage |
|---|---|
| Purpose and architecture | [architecture.md](architecture.md), drafted from inspected code. The design intent is not confirmed by the maintainers. |
| Engineering standards | [standards.md](standards.md): 10 rules, each with path triggers |
| Verification | Partial. `mvn -B verify` builds from Maven Central alone (P2, [ADR 0001](adr/0001-restore-kepler-annotation-sources.md)) and runs the codec and ACK-path suites ([testing.md](testing.md)). The server pipeline and registry are untested. |
| Work and collaboration | **Gap** (D3) |
| Environment | Partial: ZooKeeper and config sources are documented, and [build-and-run.md](build-and-run.md) has a tested local procedure. |
| Decisions and vocabulary | [adr/README.md](adr/README.md) (4 accepted), [translation-glossary.md](translation-glossary.md) |
| Workflow selection | Default routing via [AGENTS.md](../AGENTS.md) |

## Adoption record

**Approach:** Adopt our recommended baseline (user choice, 2026-12-20).
**Workflow selection:** Default for matching tasks (user choice, 2026-12-20).

| Practice | Disposition | Source or decision | Scope and rationale |
|---|---|---|---|
| Bug fixes need original-failure evidence; criteria are defined before implementation | Established | Shared agent-engineering workflow contract | All changes. Tests run with `mvn -B verify`; behavioural test IDs are catalogued in [testing.md](testing.md). |
| P1: standards index with stable rule IDs | Accepted | User, 2026-12-20 → [standards.md](standards.md) | Rules come from the audit. Known violations are separate work. |
| P4: ADR convention | Accepted | User, 2026-12-20 → [adr/README.md](adr/README.md) | Real decisions only |
| P5: reconcile the four known-drifted `kepler.readme` entries | Accepted (done) | User, 2026-12-20 | Completed together with P7 |
| P6: `AGENTS.md` pointer with default routing | Accepted | User, 2026-12-20 → [AGENTS.md](../AGENTS.md) | Default workflow |
| README diagrams as generated SVG with English labels | Accepted | User request, 2026-12-20 | Replaces the externally hosted Chinese PNGs |
| Comments and docs in English, British spelling, glossary terms | Proposed | No adoption decision | New comments and docs |
| P2: reproducible build (publish or vendor `kepler-annotation`, or declare its repository) | Accepted (done) | User request, 2026-12-20; ADR accepted by user, 2026-12-21 → [ADR 0001](adr/0001-restore-kepler-annotation-sources.md) | Sources restored from `173f741^`, dependency removed; a clean build needs only Maven Central |
| P3: real-boundary tests (Netty `EmbeddedChannel` for the codec and ACK path; in-process ZooKeeper) | Accepted (partly done) | User request, 2026-12-21 → [testing.md](testing.md) | Codec and ACK path done (`CODEC-001`–`014`, `ACK-001`–`010`) and client proxy (`PROXY-001`–`002`). The server pipeline and in-process ZooKeeper are still open. The tests uncovered pre-existing defects. The Jackson response and `AckFuture` defects are fixed ([testing.md § Fixed defects](testing.md#fixed-defects)); the JDK 16+ startup failure is fixed ([ADR 0003](adr/0003-jdk16-without-add-opens.md)); generic serial ID 10 and the negative round-trip time for timed-out calls remain open ([§ Known gaps](testing.md#known-gaps)). |
| P7: correct the remaining stale `kepler.readme` entries | Accepted (done) | User, 2026-12-20 | All 31 keys resolve to code; 3 entries with no code equivalent removed |
| D3: requirements owner, tracker and commit/branch/PR conventions | Pending | — | Blocks publication conventions only |
