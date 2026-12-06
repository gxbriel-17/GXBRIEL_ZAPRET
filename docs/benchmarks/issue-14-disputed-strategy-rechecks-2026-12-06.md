# Issue #14: disputed strategy live rechecks

**Application under test:** 1ba079a (main after PR #51). One Windows host/network; each row is a fresh elevated WinDivert session. The report intentionally omits adapter identity and process IDs.

# Fresh application-flow rechecks for disputed strategies

Three fresh engine sessions per strategy. Each attempt creates new probes after WinDivert readiness. `WORK` requires canonical target responses, YouTube video bytes, and Discord Gateway Hello; otherwise it is not promoted to WORK.

| Strategy | Sample | WinDivert ready | Canonical targets | Production WORK | Duration | Detail |
|---|---:|:---:|:---:|:---:|---:|---|
| GX-C01 | 1 | True | False | False | 26,33s | Canonical HTTP target checks did not pass. |
| GX-C01 | 2 | True | False | False | 13,11s | Canonical HTTP target checks did not pass. |
| GX-C01 | 3 | True | True | False | 10,03s | YouTube: получение тестовой ссылки: тайм-аут; передача видео не проверена · Discord: API + WebSocket Hello получены; вход в аккаунт и голос не проверены · Голос не проверен. |
| GX-C21 | 1 | True | True | False | 8,90s | YouTube: получено 2048 КиБ видео; первые данные 19 мс; 83,89 Мбит/с за 200 мс; короткий замер, длительное воспроизведение не проверено · Discord: API/Gateway: тайм-аут · Голос не проверен. |
| GX-C21 | 2 | True | True | False | 16,05s | YouTube: YouTube не предоставил пригодный поток тестового ролика; это не доказательство блокировки · Discord: API/Gateway: тайм-аут · Голос не проверен. |
| GX-C21 | 3 | True | True | False | 8,93s | YouTube: получено 2048 КиБ видео; первые данные 21 мс; 81,05 Мбит/с за 207 мс; короткий замер, длительное воспроизведение не проверено · Discord: API/Gateway: тайм-аут · Голос не проверен. |
| GX-C25 | 1 | True | True | False | 5,40s | YouTube: YouTube не предоставил пригодный поток тестового ролика; это не доказательство блокировки · Discord: API + WebSocket Hello получены; вход в аккаунт и голос не проверены · Голос не проверен. |
| GX-C25 | 2 | True | True | False | 8,98s | YouTube: получено 2048 КиБ видео; первые данные 17 мс; 84,31 Мбит/с за 199 мс; короткий замер, длительное воспроизведение не проверено · Discord: API/Gateway: тайм-аут · Голос не проверен. |
| GX-C25 | 3 | True | True | False | 15,67s | YouTube: получено 2048 КиБ видео; первые данные 18 мс; 81,84 Мбит/с за 205 мс; короткий замер, длительное воспроизведение не проверено · Discord: API/Gateway: тайм-аут · Голос не проверен. |

- **GX-C01**: ready 3/3; canonical pass 1/3; verified WORK 0/3.
- **GX-C21**: ready 3/3; canonical pass 3/3; verified WORK 0/3.
- **GX-C25**: ready 3/3; canonical pass 3/3; verified WORK 0/3.


## Interpretation

- GX-C01 passed canonical HTTP targets only once in three attempts; two attempts had target failures. It produced no verified YouTube video + Discord Gateway WORK.
- GX-C21 and GX-C25 passed canonical targets in all attempts but never completed both production application flows. Discord Gateway timeouts (and intermittent YouTube test-link/data failures) make these outcomes inconclusive, not confirmed BROKEN.
- No disputed strategy produced a false verified WORK in these nine rechecks. This narrows the old discrepancy but does not establish a population false-positive rate; network conditions remain transient.
- The full scan and five Fast Pick samples are in [issue-12-live-39-2026-12-06.md](issue-12-live-39-2026-12-06.md).