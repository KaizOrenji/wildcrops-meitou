# [Meitou] KENSHI: WILD CROPS

Independent MeitouClient adaptation of [KENSHI: WILD CROPS](https://steamcommunity.com/sharedfiles/filedetails/?id=3835169773) by MENTAL, adapted by KaizOrenji with AI-assisted development.

Discover harvestable wild plants of six crops according to the biome. Plants regrow across game days and persist via the mod save data. Compatibility code corrects only the wheat container capacity in memory to accommodate vanilla 5×5 wheat; no original FCS record is shipped.

Requires **MeitouClient 0.53.0** and the original Workshop mod. Enable the original first, then this code-only port below it. The original RE_Kenshi native DLL is not used by Meitou; its own FCS data stays with the original subscription. This package contains no original author data, native DLL, artwork or configuration files. Its own FCS file has zero records and a dependency on the original mod. No duplicate data definitions.

81/81 CPU fixture checks passed in both English and French with official Meitou 0.53.0 libraries, 28 actual original data records loaded once and real vanilla item records in memory, loader, wheat capacity, harvest, regrowth, persistence and translations. Full game session and graphics remain unvalidated. Earlier 0.25 edition stays separate. This is an unofficial beta, not an endorsed port. See BUILD.md and PROVENANCE.md.
0.2.4: missing original data now prevents activation and malformed saved plant data is validated atomically. See CHANGELOG.md.

0.2.5 preserves the native sidecar byte-for-byte after invalid plant JSON, and remains read-only until a successful valid restore. 19 additional actual ModHost sidecar checks passed.
