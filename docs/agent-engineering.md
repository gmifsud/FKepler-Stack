---
title: Project workflow guide
type: context-map
date: 2026-12-20
revision: 3633dde
adoption_approach: pending
workflow_selection: pending
tags: [agent-engineering, context-map, kepler]
---

# Project workflow guide

**Scope:** this repository, which is a single Maven module (`com.kepler:kepler-all`).
**Purpose:** find the current project authorities. This map grants no execution or publication permissions. It does not show that any check passes.

## Source map

| Concern | Read when | Authoritative source |
|---|---|---|
| Instructions | Every task | **None exists.** There is no `AGENTS.md` or `CLAUDE.md`. Host defaults apply. |
| Purpose and architecture | Before changing module boundaries, wiring or the invocation path | [architecture.md](architecture.md) (descriptive, not normative) |
| Configuration keys and defaults | Before reading or changing any `PropertiesUtils.get(...)` key | The code's inline defaults. [`kepler.readme`](../src/main/resources/kepler.readme) has drifted; see [architecture.md § Configuration model](architecture.md#configuration-model) |
| Spring wiring | Before adding or replacing an extension point | [`src/main/resources/kepler-server.xml`](../src/main/resources/kepler-server.xml) → [`kepler-core.xml`](../src/main/resources/kepler-core.xml) → `kepler-<area>.xml` |
| Known defects and security posture | Before any change to `connection`, `ack`, `serial`, `token`, `zookeeper` or `transaction` | [audits/2026-12-20-backend-audit.md](audits/2026-12-20-backend-audit.md) |
| Comment and code discrepancies | When a comment's claim matters to the change | [architecture.md § Comments that contradict the code](architecture.md#comments-that-contradict-the-code) |
| Vocabulary and translation | When writing comments or docs, or reading former Chinese terms | [translation-glossary.md](translation-glossary.md) |
| Dependencies and build | Identifying versions; cwd: repository root | [`pom.xml`](../pom.xml). Its declared build lifecycle is the only command catalogue; there are no scripts or CI. |
| Vendored third-party code | Before editing anything under `src/main/java/com/kepler/com/caucho/**` or `.../org/apache/**` | No owner is documented. These are repackaged forks; treat them as third-party. |
| Tests | Any behavioural change | **None exist.** There is no `src/test`. |
| Requirements and tracker | Planning | **Not established.** |
| Commit, branch and PR conventions | Publishing | **Not established.** The history uses short Chinese messages; no convention is documented. |
| Environment | Running the framework | A ZooKeeper ensemble is required. Configuration comes from `classpath:kepler.conf` (overridable with `-Dconf`), which this repository does not ship. **No local isolation procedure is documented.** |

## Documentation baseline coverage

| Topic | Coverage | Gap or note |
|---|---|---|
| Purpose and architecture | Drafted from inspected code | [architecture.md](architecture.md). The intent behind the design is not confirmed by the maintainers. |
| Engineering standards | **Gap** | No standards exist. Proposal P1. |
| Verification | **Gap** | The build cannot resolve `com.kepler:kepler-annotation:0.0.14` (`pom.xml:19-23`), and there are no tests. Proposals P2 and P3. |
| Work and collaboration | **Gap** | Pending decision D3. |
| Environment | Partial | ZooKeeper and the config-file sources are documented above. There is no local stack procedure. |
| Decisions and vocabulary | Partial | The glossary exists. There are no ADRs; proposal P4. |
| Workflow selection | **Pending** | Decision D2. |

## Adoption record

**Approach:** Pending. No explicit choice has been made between *Preserve and complement existing standards* and *Adopt our recommended baseline* (recommended; there are no existing standards to preserve).
**Workflow selection:** Pending. No explicit choice has been made between *On demand* and *Default for matching tasks*.

| Practice | Disposition | Source or decision | Scope and rationale |
|---|---|---|---|
| Bug fixes need original-failure evidence; criteria are defined before implementation | Established | Shared agent-engineering workflow contract | All changes. The project currently has no mechanism to meet this (see P2 and P3). |
| Comments and docs in English, with British spelling | Proposed | 2026-12-20 translation | All new comments and docs. The glossary is the vocabulary owner. |
| P1: a small standards index with stable rule IDs, seeded from the audit (for example: no unrestricted deserialisation, ZooKeeper ACLs required, finite frame limits) | Proposed | No adoption decision | `connection`, `serial`, `zookeeper`. Prevents the critical audit classes from recurring. |
| P2: a reproducible build: publish or vendor `kepler-annotation`, or declare its repository | Proposed | No adoption decision | Blocks every executable check |
| P3: real-boundary tests for the frame codec, the Hessian envelope and ACK correlation (Netty `EmbeddedChannel` plus an in-process ZooKeeper `TestingServer`) | Proposed | No adoption decision | The critical paths have no tests (audit § Build and test determinism) |
| P4: ADRs for the security remediations (deserialisation allow-list, ZooKeeper ACL model) | Proposed | No adoption decision | Significant trade-offs: wire compatibility and operational ACL management |
| P5: reconcile `kepler.readme` with the code defaults, or generate it from the code | Proposed | No adoption decision | Four drifted entries documented |
| P6: a short `AGENTS.md` that points to this guide | Proposed | No instruction entrypoint exists to edit | Not created, because creating a governance entrypoint needs explicit acceptance |
| D1: documentation approach | Pending | — | Blocks promoting any Proposed row above to Accepted |
| D2: workflow selection | Pending | — | Blocks default task-to-skill routing in instructions |
| D3: requirements owner, tracker and commit/branch/PR conventions | Pending | — | Blocks publication conventions only |

## Workflow routing (shown for D2; not active)

If you choose *Default for matching tasks*, P6's `AGENTS.md` would contain:

> For development tasks, use the installed agent-engineering skill matching the requested outcome. Use `deliver-change` for full implementation; use the relevant phase skill (`plan-change`, `implement-change`, `verify-change`, `review-change`, `review-pr`, `remediate-findings`, `publish-change`) for narrower requests. Read `docs/agent-engineering.md` for routing and applicable sources. Explicit task limits and project authorities govern. Report a missing skill; do not treat this reference as permission to install or publish.
