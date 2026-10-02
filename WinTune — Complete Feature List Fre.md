WinTune — Complete Feature List: Free / Freemium / Premium
🆓 TIER 1 — FREE (Apache-2.0, Forever Free)

Target: Individuals, hobbyists, students, single-machine users
License: Apache-2.0, free forever
Support: GitHub issues only, no SLA
Price: $0

1. Diagnostic Domain (Read-Only)
#	Feature	Description
1	Full System Check	Hardware, CPU, memory profile, drive allocation, uptime, security state
2	PC Slow Bottlenecks	High-consumption processes, memory exhaustion, I/O bottlenecks
3	Hardware & PnP Devices	Queries Plug and Play subsystem for hardware with non-zero problem codes
2. Cleanup Domain (Safe & Path-Guarded)
#	Feature	Description
4	Safe Cache Cleanup	Windows %TEMP%, prefetch, thumbnail caches, error dumps, locked-file tolerance
5	Deep Component Cleanup	System restore point + safe cleanup + DISM /StartComponentCleanup
6	Recycle Bin Cleanup	Cleans recycle bins across all fixed logical drives
7	Browser Cache Cleanup	Edge, Chrome, Brave, Firefox cache purge — preserves passwords, cookies, bookmarks
8	Developer Package Store Cleanup	npm, pnpm, Yarn, NuGet, pip, Gradle, Cargo, VS Code, JetBrains caches
9	Docker Safe Prune	Stopped containers, unused networks, dangling images, build caches — never volumes
3. Repair & Remediation Domain
#	Feature	Description
10	Windows Component Repair	DISM /RestoreHealth + SFC /scannow
11	Windows Update Repair	Resets SoftwareDistribution and Catroot2 with rollback safeguards
12	Internet Repair	DNS flush, DHCP release/renew, gateway reachability validation
13	Network Reset	Winsock catalog + TCP/IP stack reset via native netsh
14	Peripheral Repair	Windows Audio, Bluetooth, Print Spooler service restarts + queue cleanup
4. Storage & Filesystem Domain
#	Feature	Description
15	Drive Capacity Analysis	Capacity assessment + volume health across NTFS and ReFS
16	Large File Finder	Discovers files exceeding 1 GB for user review
17	Duplicate File Scanner	Multi-stage byte sizing + SHA-256 cryptographic hashing
18	Drive Optimization	TRIM for SSDs, defragmentation for HDDs (media-aware)
5. System Health & Environment Domain
#	Feature	Description
19	Startup Program Inventory	Run registry keys + startup directories, publisher validation, impact metrics
20	Windows Defender & Firewall Security	Real-time protection, AV signature freshness, firewall profiles
21	System Error Event Diagnostics	Parses System Event Log for critical errors, driver warnings, kernel failures
22	Battery & Power Health	Battery wear, discharge rates, HTML battery reports via powercfg
6. Core Platform (Free)
#	Feature	Description
23	WPF Operations Cockpit	75% workspace / 25% side panel, hardware-accelerated rendering
24	Live Telemetry Feeds	Real-time operation progress and subsystem status
25	Per-Operation UAC Elevation	Runs as standard user; UAC prompted only when needed
26	Full Safety Model	Path allowlist, reparse protection, admin boundary, deterministic disposal
27	JSON Reports	Machine-readable operation reports
28	HTML Reports	Styled HTML summaries
29	TXT Reports	Plain-text audit logs
30	Portable Executable	Single-file, no .NET dependency
31	Inno Setup Installer	Per-user, PrivilegesRequired=lowest
32	Zero Telemetry	No analytics, no tracking, no background daemons
33	100% Offline	Zero cloud, zero backend, zero accounts
34	Report Pruning	Auto-prunes older reports, keeps latest set
35	Local Data Isolation	All data in %LOCALAPPDATA%\WinTune\

TOTAL FREE: 22 operations + 13 platform features = 35 features

💠 TIER 2 — FREEMIUM / WinTune Pro

Target: IT pros, MSPs, power users, small shops
License: Per-user, commercial use allowed
Support: Documentation only + auto-reply ("sold as-is")
Price: $49 one-time

Automation
#	Feature	Description
36	Silent CLI Mode	wintune.exe --profile safe --json --quiet
37	Scheduled Maintenance	Task Scheduler integration — "run every Sunday 3 AM"
38	Custom Operation Profiles (Runbooks)	JSON-defined sequences: Diagnose → Clean → Repair → Report
39	Exit Codes & Machine-Readable Output	For CI/scripting integration
40	Headless Mode	Run operations without UI
Reporting
#	Feature	Description
41	PDF Executive Reports	Branded cover page, summary, findings, appendix
42	Benchmark Mode	Before/after performance snapshot (boot time, disk I/O, memory)
43	Signed Report Bundles	SHA-256 + HMAC tamper-evident reports
44	Operation History Export	CSV/JSON for trend analysis
45	Multi-Format Export	Combine JSON + HTML + PDF + CSV in one run
Power Tools
#	Feature	Description
46	Advanced SHA-256 Dedup	Cross-drive, network-share duplicate scanning
47	Custom Cleanup Targets	User-defined paths with safety guardrails
48	Operation History Database	Local SQLite for querying past runs
49	Report Comparison	Diff two runs to see what changed
50	Batch Operation Queue	Queue multiple operations, run sequentially
Pro Platform
#	Feature	Description
51	Commercial Use License	Use in business environments
52	Lifetime Updates	All future Pro operations included
53	Roadmap Vote	Influence what gets built next (GitHub poll)
54	Offline License Key	HMAC-signed, no phone-home, no cloud
55	Priority Bug Fixes	Pro issues triaged first

TOTAL PRO: 20 additional features

💎 TIER 3 — PREMIUM / WinTune Enterprise

Target: Enterprises, government, defense, healthcare, finance
License: Per-organization, unlimited internal machines
Support: Deliberately none — docs-only, sold as-is
Price: $299 one-time (per organization)

Fleet & Deployment
#	Feature	Description
56	Signed MSI Installer	SCCM / Intune / Group Policy / PDQ Deploy compatible
57	Silent Install Flags	msiexec /i wintune.msi /qn LICENSEKEY=...
58	Air-Gapped Mode	Offline activation, no DNS lookups, no outbound calls ever
59	Multi-Machine Report Aggregation	Local-only merge of JSON reports from N machines into fleet dashboard
60	Fleet Health Dashboard	HTML landing page (local, offline) showing all machine statuses
61	Bulk Deployment Scripts	PowerShell DSC, Ansible, Chef, Puppet templates
Compliance & Governance
#	Feature	Description
62	Audit Log Export	SMB share, syslog, or local folder (SIEM-friendly)
63	Compliance Baseline	Define "golden config"; WinTune detects drift across machines
64	Signed Operation Definitions	Every operation ships with HMAC signature for security team verification
65	Compliance Pack	Pre-filled security questionnaire, SOC2-lite template, DPA, indemnification clause
66	Regulatory Report Templates	HIPAA, PCI-DSS, GDPR, SOX-ready report formats
67	Change Tracking	Full audit trail of what changed on which machine when
68	Rollback Verification	Confirms every remediation is reversible
Automation at Scale
#	Feature	Description
69	Runbook Policy Engine	Declarative policies: if (diskfree < 15%) then deep_clean()
70	Local RPC / Named Pipe API	Other tools can call WinTune (monitoring stack integration)
71	Custom Operation SDK	Write custom operations in C#, sign them, deploy them
72	Pre/Post Snapshots	Restore-point creation + rollback with verification
73	Conditional Execution	Run operations only if conditions met
74	Parallel Fleet Execution	Run operations across N machines simultaneously
75	Webhook / Event Triggers	Fire operations on local events (no cloud)
Premium Intelligence
#	Feature	Description
76	Storage Prognostics	SMART analysis, drive failure prediction, wear trending
77	Hardware Lifecycle Reports	Battery degradation curves, PnP problem trends
78	Deep Network Diagnostics	Advanced packet-level stack inspection
79	Performance Baselines	Establish machine-specific performance norms
80	Anomaly Detection	Flag deviations from baseline
81	Capacity Forecasting	Predict when drives will fill
82	Thermal & Power Analysis	CPU/GPU thermal trends, power draw patterns
Premium Differentiators
#	Feature	Description
83	White-Label / Co-Brand	Replace Digi Tracks logo with your own (MSP reselling)
84	Custom Branding	Reports, installer, UI branded to your org
85	Extended Legal Indemnification	For regulated industries
86	Lifetime Enterprise Updates	All future Enterprise features included
87	Priority Roadmap Influence	Direct input on Enterprise roadmap (GitHub poll)
88	Multi-Site License	Deploy across multiple physical locations
89	Subsidiary Coverage	Cover parent + subsidiary organizations
90	Custom Operation Development	Digi Tracks builds bespoke operations for you (quoted separately)

TOTAL ENTERPRISE: 35 additional features

📊 MASTER COMPARISON TABLE
Capability	Free	Pro ($49)	Enterprise ($299)
All 26 base operations	✅	✅	✅
Full safety model	✅	✅	✅
Zero telemetry	✅	✅	✅
100% offline	✅	✅	✅
JSON/HTML/TXT reports	✅	✅	✅
Portable exe	✅	✅	✅
Inno Setup installer	✅	✅	✅
WPF Cockpit UI	✅	✅	✅
Live telemetry	✅	✅	✅
Per-operation UAC	✅	✅	✅
Report pruning	✅	✅	✅
CLI / silent mode	—	✅	✅
Scheduled runs	—	✅	✅
Custom profiles / runbooks	—	✅	✅
Headless mode	—	✅	✅
Exit codes	—	✅	✅
PDF executive reports	—	✅	✅
Benchmark mode	—	✅	✅
Signed report bundles	—	✅	✅
History export	—	✅	✅
Multi-format export	—	✅	✅
Advanced SHA-256 dedup	—	✅	✅
Custom cleanup targets	—	✅	✅
History database	—	✅	✅
Report comparison	—	✅	✅
Batch queue	—	✅	✅
Commercial use	—	✅	✅
Lifetime updates	—	✅	✅
Roadmap vote	—	✅	✅
Offline license key	—	✅	✅
Priority bug fixes	—	✅	✅
Signed MSI installer	—	—	✅
Silent install flags	—	—	✅
Air-gapped mode	—	—	✅
Multi-machine aggregation	—	—	✅
Fleet health dashboard	—	—	✅
Bulk deployment scripts	—	—	✅
Audit log export	—	—	✅
Compliance baseline	—	—	✅
Signed operations	—	—	✅
Compliance pack / DPA	—	—	✅
Regulatory templates	—	—	✅
Change tracking	—	—	✅
Rollback verification	—	—	✅
Runbook policy engine	—	—	✅
Local RPC / API	—	—	✅
Custom Operation SDK	—	—	✅
Pre/post snapshots	—	—	✅
Conditional execution	—	—	✅
Parallel fleet execution	—	—	✅
Webhook triggers	—	—	✅
Storage prognostics	—	—	✅
Hardware lifecycle reports	—	—	✅
Deep network diagnostics	—	—	✅
Performance baselines	—	—	✅
Anomaly detection	—	—	✅
Capacity forecasting	—	—	✅
Thermal & power analysis	—	—	✅
White-label	—	—	✅
Custom branding	—	—	✅
Extended indemnification	—	—	✅
Lifetime enterprise updates	—	—	✅
Priority roadmap influence	—	—	✅
Multi-site license	—	—	✅
Subsidiary coverage	—	—	✅
Custom operation development	—	—	✅
Support	None	None	None
Price	$0	$49	$299
License	Apache-2.0	Per-user	Per-org
📈 SUMMARY COUNTS
Tier	Operations	Platform Features	Total Features	Price
Free	22	13	35	$0
Pro	+0	+20	55 total	$49
Enterprise	+0	+35	90 total	$299
🔒 SACRED RULES (Never Gate These)

These must always be free, or the entire positioning collapses:

Safety model (path allowlist, UAC boundary, reparse protection)

Zero telemetry

100% offline / local-only

All 22 base operations

All report formats (JSON/HTML/TXT)

No registry cleaning (philosophy)

No nag screens

No feature crippling

No ads

No user accounts

🎯 IMPLEMENTATION ORDER

Week 1: Launch Free (GitHub + Winget + one Reddit post)
Week 2–4: Measure downloads
Week 5: If 500+ downloads → build Pro (features 36–55)
Week 6–8: Launch Pro on Gumroad
Week 9+: Wait for first enterprise to ask → build Enterprise (features 56–90)

❓ What Do You Want Next?

Pick one, and I'll write it ready to paste:

A) README section with this tier table (GitHub-ready)
B) Gumroad product pages for Pro + Enterprise
C) Winget manifest (YAML)
D) r/sysadmin + Show HN launch posts
E) All of the above

Say "draft A" through "draft E" — or "draft all" — and I'll write every one.