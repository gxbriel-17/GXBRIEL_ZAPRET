# GXBRIEL_ZAPRET — Strategy Provenance Audit

## Summary

Current code-defined baseline contains **39 strategies**:

- **9 built-in UI strategies** from `PresetService.BuiltIns()`.
- **30 catalog probe candidates** from `ComboStrategyCatalog.All`.

The checklist label says "37 strategies", but the current code ships 39 code-defined baseline entries. This document records the actual implementation rather than forcing the count to match an outdated label.

All entries target engine `winws2` / `zapret2` argument syntax.

## Source Taxonomy

| Source | Meaning |
| --- | --- |
| `GX_CUSTOM` | GX-authored composition or product-specific UX strategy. |
| `FLOWSEAL_ADAPTED` | Flowseal/general strategy translated to GX `winws2` argument tokens and runtime paths. |
| `ZAPRET2UI_ADAPTED` | Existing Zapret2UI/GX combo pattern adapted to the current `winws2` runtime. |
| `UPSTREAM_ZAPRET2_ADAPTED` | Built from upstream zapret2/nfqws technique families and translated to GX profiles. |
| `YOUTUBEDISCORD_ADAPTED` | Built from youtubediscord-style Discord/YouTube examples and translated to stock shipped blobs/verbs. |

## Built-In Strategies

| ID | Name | Source | Parameters | Target Services | Compatible Lists |
| --- | --- | --- | --- | --- | --- |
| BI-01 | Комбо (рекомендуемый) | ZAPRET2UI_ADAPTED | SNI-routed combo; Discord `hostfakesplit`; YouTube fake+`multidisorder`; Discord voice STUN/QUIC fake | Discord web/login/media/voice, YouTube, fallback TLS | `discord`, `youtube`, optional `exclude` |
| BI-02 | Комбо — отечественный (VK, целевой) | GX_CUSTOM | SNI-routed combo; Discord/fallback `hostfakesplit:host=vk.com`; YouTube fake+`multidisorder` | Discord, YouTube, fallback TLS | `discord`, `youtube`, optional `exclude` |
| BI-03 | Комбо — Flowseal ALT10 (двойной fake + ts) | FLOWSEAL_ADAPTED | Double fake ClientHello `tls_google` + `tls_vk`, `tcp_ts=-1000`; VK QUIC voice fake | Discord gateway/media/voice, YouTube | `discord`, `youtube`, optional `exclude` |
| BI-04 | Комбо — Flowseal ALT11 (fake+ts → seqovl) | FLOWSEAL_ADAPTED | Fake `tcp_ts` prime + `multisplit` `seqovl=681/664`, google ClientHello overlap | Discord gateway/media/voice, YouTube | `discord`, `youtube`, optional `exclude` |
| BI-05 | Комбо — Flowseal (multisplit seqovl) | FLOWSEAL_ADAPTED | `multisplit:pos=2` with large `seqovl` and `tls_google` overlap | Discord, YouTube, fallback TLS, voice | `discord`, `youtube`, optional `exclude` |
| BI-06 | Комбо — Flowseal ALT (fake+fakedsplit) | FLOWSEAL_ADAPTED | Fake `tcp_ts` + `fakedsplit` on fakes | Discord, YouTube, fallback TLS, voice | `discord`, `youtube`, optional `exclude` |
| BI-07 | Комбо — окно (wssize) | UPSTREAM_ZAPRET2_ADAPTED | `multisplit` + `wssize:wsize=1:scale=6`; YouTube fake+`multidisorder` | Stubborn Discord login blocks, YouTube, voice | `discord`, `youtube`, optional `exclude` |
| BI-08 | Discord — голос (QUIC-фейк) | GX_CUSTOM | Discord media TLS light split + Discord/STUN UDP fake QUIC blob | Discord voice/media only | `discord` |
| BI-09 | Discord — адаптивный (circular, эксперим.) | GX_CUSTOM | `circular` orchestration with hostfakesplit -> ALT10 -> ALT11 strategies, plus QUIC/voice profiles | Discord web/login/gateway/media/voice only | `discord` |

## Catalog Probe Candidates

| ID | Name | Source | Parameters | Target Services | Compatible Lists |
| --- | --- | --- | --- | --- | --- |
| CAT-01 | DC: send→syndata→fake ack→multisplit seqovl | YOUTUBEDISCORD_ADAPTED | `send`, `syndata`, fake `tcp_ack=-66000:tcp_ts_up`, `multisplit seqovl=700` | Discord TLS/login/media plus QUIC/voice combo wrapper | `discord`, `youtube`, generated probe scope |
| CAT-02 | DC legacy: fake ts → multidisorder sld seqovl | YOUTUBEDISCORD_ADAPTED | fake `tcp_ts=-1000`, `multidisorder_legacy`, `seqovl=sld+1` | Discord TLS/login plus combo wrapper | `discord`, `youtube`, generated probe scope |
| CAT-03 | DC media: syndata → fake badack → multisplit seqovl | YOUTUBEDISCORD_ADAPTED | `syndata`, fake bad ACK/autottl, clean `multisplit seqovl=336` | Discord media/high TCP plus combo wrapper | `discord`, `youtube`, generated probe scope |
| CAT-04 | Окно wssize 1:6 | UPSTREAM_ZAPRET2_ADAPTED | `wssize:wsize=1:scale=6` | Stubborn TLS blocks plus combo wrapper | `discord`, `youtube`, generated probe scope |
| CAT-05 | Окно wssize 1:6 + seqovl tls_google | UPSTREAM_ZAPRET2_ADAPTED | `multisplit seqovl=1` with `tls_google`, then `wssize` | TLS blocks plus combo wrapper | `discord`, `youtube`, generated probe scope |
| CAT-06 | Окно wssize 1:6 + fake ts md5 | UPSTREAM_ZAPRET2_ADAPTED | fake `tls_google` with `tcp_md5:tcp_ts=-1000`, then `wssize` | TLS blocks plus combo wrapper | `discord`, `youtube`, generated probe scope |
| CAT-07 | ALT11/12: fake ts → multisplit seqovl 681 | FLOWSEAL_ADAPTED | fake `tcp_ts` prime + `multisplit seqovl=681` | Discord/YouTube combo probe | `discord`, `youtube`, generated probe scope |
| CAT-08 | ALT: fake ts → multisplit seqovl 664 | FLOWSEAL_ADAPTED | fake `tcp_ts` prime + `multisplit seqovl=664` | Discord/YouTube combo probe | `discord`, `youtube`, generated probe scope |
| CAT-09 | YT: multisplit 2,midsld-2 seqovl tls | UPSTREAM_ZAPRET2_ADAPTED | `multisplit:pos=2,midsld-2`, `seqovl=1`, `tls_google` overlap | YouTube TLS plus combo wrapper | `youtube`, `discord`, generated probe scope |
| CAT-10 | YT googlevideo: multidisorder multi-pos | UPSTREAM_ZAPRET2_ADAPTED | `multidisorder` across host/sld/sni/endhost markers | YouTube/googlevideo plus combo wrapper | `youtube`, `discord`, generated probe scope |
| CAT-11 | YT актуальный: fake dupsid → multidisorder SNI | UPSTREAM_ZAPRET2_ADAPTED | fake `tls_mod=rnd,dupsid` + SNI-marker `multidisorder` | YouTube plus combo wrapper | `youtube`, `discord`, generated probe scope |
| CAT-12 | FAKE md5sig + multidisorder midsld | UPSTREAM_ZAPRET2_ADAPTED | fake `tcp_md5:tcp_seq=-10000` + `multidisorder:pos=1,midsld` | Broad TLS combo probe | `discord`, `youtube`, generated probe scope |
| CAT-13 | FAKE autottl + multisplit midsld | UPSTREAM_ZAPRET2_ADAPTED | fake autottl + `multisplit:pos=midsld` | Broad TLS combo probe | `discord`, `youtube`, generated probe scope |
| CAT-14 | fakedsplit md5sig midsld | UPSTREAM_ZAPRET2_ADAPTED | `fakedsplit:pos=midsld:tcp_md5` | Broad TLS combo probe | `discord`, `youtube`, generated probe scope |
| CAT-15 | hostfakesplit ts md5 | UPSTREAM_ZAPRET2_ADAPTED | `hostfakesplit:host=www.google.com:tcp_ts=-1000:tcp_md5` | Discord gateway-safe TLS plus combo wrapper | `discord`, `youtube`, generated probe scope |
| CAT-16 | hostfakesplit md5 ×6 | UPSTREAM_ZAPRET2_ADAPTED | `hostfakesplit:host=www.google.com:tcp_md5:repeats=6` | Discord/TLS plus combo wrapper | `discord`, `youtube`, generated probe scope |
| CAT-17 | hostfakesplit + wssize | UPSTREAM_ZAPRET2_ADAPTED | `hostfakesplit` plus `wssize` | Discord login/TLS plus combo wrapper | `discord`, `youtube`, generated probe scope |
| CAT-18 | hostfakesplit MS-host | GX_CUSTOM | `hostfakesplit:host=www.microsoft.com` with `tcp_ts/tcp_md5` | Domestic/alternate fake-host TLS probe | `discord`, `youtube`, generated probe scope |
| CAT-19 | hostfakesplit VK-host ts md5 | GX_CUSTOM | `hostfakesplit:host=vk.com:tcp_ts=-1000:tcp_md5` | Russian ISP domestic fake-host probe | `discord`, `youtube`, generated probe scope |
| CAT-20 | hostfakesplit ozon.ru md5 ×6 | GX_CUSTOM | `hostfakesplit:host=ozon.ru:tcp_md5` | Russian ISP domestic fake-host probe | `discord`, `youtube`, generated probe scope |
| CAT-21 | DC отеч.: fake VK-CH md5 → multidisorder | GX_CUSTOM | fake `tls_vk` with md5/autottl + `multidisorder` | Discord domestic ClientHello probe | `discord`, `youtube`, generated probe scope |
| CAT-22 | DC отеч.: fake Sber-CH md5 → multidisorder | GX_CUSTOM | fake `tls_sber` with md5/autottl + `multidisorder` | Discord domestic ClientHello probe | `discord`, `youtube`, generated probe scope |
| CAT-23 | hostfakesplit Sber-host ts md5 | GX_CUSTOM | `hostfakesplit:host=sberbank.ru:tcp_ts=-1000:tcp_md5` | Russian ISP domestic fake-host probe | `discord`, `youtube`, generated probe scope |
| CAT-24 | hostfakesplit Gos-host ts md5 | GX_CUSTOM | `hostfakesplit:host=gosuslugi.ru:tcp_ts=-1000:tcp_md5` | Russian ISP domestic fake-host probe | `discord`, `youtube`, generated probe scope |
| CAT-25 | DC отеч.: fake Gos-CH md5 → multidisorder | GX_CUSTOM | fake `tls_gos` with md5/autottl + `multidisorder` | Discord domestic ClientHello probe | `discord`, `youtube`, generated probe scope |
| CAT-26 | Flowseal ALT10: двойной fake ts | FLOWSEAL_ADAPTED | fake `tls_google` + fake `tls_vk`, both `tcp_ts=-1000` | Flowseal ALT10-style combo probe | `discord`, `youtube`, generated probe scope |
| CAT-27 | Flowseal ALT11: fake ts → seqovl | FLOWSEAL_ADAPTED | fake `tls_google:tcp_ts` + `multisplit seqovl=681` | Flowseal ALT11-style combo probe | `discord`, `youtube`, generated probe scope |
| CAT-28 | DC: fake badseq dupsid → multisplit sld+1 | YOUTUBEDISCORD_ADAPTED | fake bad sequence/dupsid/autottl + `multisplit:pos=sld+1` | Discord TLS probe | `discord`, `youtube`, generated probe scope |
| CAT-29 | DC: fake badsum dupsid → multidisorder sld+1 | YOUTUBEDISCORD_ADAPTED | fake bad checksum/dupsid/autottl + `multidisorder` | Discord TLS probe | `discord`, `youtube`, generated probe scope |
| CAT-30 | SEQOVL tls_google 652 pos=2 | UPSTREAM_ZAPRET2_ADAPTED | `multisplit:pos=2:seqovl=652:seqovl_pattern=tls_google` | TLS sequence-overlap probe | `discord`, `youtube`, generated probe scope |

## Verification Notes

- `PresetService.BuiltIns()` and `ComboStrategyCatalog.All` are code-defined and loaded without repo profile files.
- `PresetService.Load()` seeds these into the local profile pool as built-in/read-only entries.
- `StageBPersistenceAndRuntimeTests.BuiltinStrategyCatalog_LoadsBaselineStrategies_FromCodeCatalog` verifies the baseline catalog is non-empty, has recommended built-ins, and fingerprints are loaded into `PresetService.All`.

## Open Count Question

`PRV-01` originally asked for "all 37 strategies". Current code contains 39 code-defined baseline strategies. If exactly 37 is still a product requirement, two strategies must be removed or the checklist wording should be updated to "39 current baseline strategies".
