# BeatLeader Steam Authentication Research VI

BoardX 0.21.4, исходная ревизия `33dc6ebc901302c541361cadf40383be6fd7c04e`. Windows PCMod, Steam. Исследовательский probe находится отдельно от production BoardX.

## Прецедент и контракт

В закреплённых снимках MultiLeaderboard Steam branch вызывает игровой `PlatformAuthenticationTokenProvider.GetAuthenticationToken`. Вариант 1.40.8 получает `IPlatformUserModel`, вариант 1.44.1 использует `IPlatform` и Unity main thread scheduler. В обоих снимках `AuthRequest` отправляет `steamTicket` с `returnUrl=/`, а `WebRequestFactory` создаёт собственные HttpClient и CookieContainer. Форк использует User-Agent вида `PC mod …`. BoardX использует `BoardX/0.21.4 AuthResearch`. Исходники форка и наличие двух архивов Stable_1.3 подтверждены отдельно от поведения опубликованных DLL. Форк не устанавливался. [1.40.8 aeb033a](https://github.com/avalage/MultiLeaderBoard/tree/aeb033aac0c46be8c5c61ee458e8aa11705aeb5b) · [1.44.1 faf4b28](https://github.com/avalage/MultiLeaderBoard/tree/faf4b28bc7e44c1a7c41a63eb6f2d11b05f38fe7) · [Stable_1.3](https://github.com/avalage/MultiLeaderBoard/releases/tag/Stable_1.3).

В серверном snapshot `POST /signin` передаёт обработку выбранному authentication scheme. `GET /user/id` получает identity из текущей cookie-сессии. Live анонимный GET `/signin` вернул 200, а `/user/id` — 204. Probe проверяет точное десятичное равенство game identity и session identity в памяти. Любое несовпадение прекращает работу до чтения метаданных. Mapping связанных аккаунтов отдельно не подтверждался. [AuthenticationController](https://github.com/BeatLeader/beatleader-server/blob/1474312940511b2810f403649cae80a15684baac/Controllers/AuthenticationController.cs) · [CurrentUserController](https://github.com/BeatLeader/beatleader-server/blob/1474312940511b2810f403649cae80a15684baac/Controllers/CurrentUserController.cs).

## Механизм проверки

Probe получает платформу через menu DI и вызывает ту же игровую обёртку, что оригинальный BL. На 1.44.1 вызов идёт из контекста Unity menu thread. Условия запуска — MainMenu, готовность Steam, штатные сообщения входа BL и готовности SS Ludus, затем двухсекундное окно без действий запуска. Эти признаки не гарантируют, что другой caller не начнёт refresh. Отмена прекращает ожидание и HTTP-операции probe. Владение Steam ticket, cache и callback остаётся у игры.

Отдельный HttpClient использует фиксированный HTTPS origin api.beatleader.com и точный список маршрутов. CookieContainer принадлежит одному запуску. Анонимное сравнение использует отдельный клиент с отключёнными cookies. Все redirects выключены. Проверка требует своей cookie и отдельного подтверждения identity. Слушатель возвращает только обезличенный результат, без proof, идентификаторов аккаунта, секретов или исходных ответов.

BSTestRunner `9e7bc918bf6b07b0f270baf2e0d982c270d1f9bf` использован без изменений. Wrapper связывает одноразовый запрос и terminal result через run ID, PID, время запуска, game version, MVID и сверку SHA-256 установленного probe. Startup ожидает 50 секунд, probe ограничен 42 секундами с момента инициализации. После выхода wrapper отдельно проверяет terminal result. Штатный выход сам по себе не считается успешной авторизацией.

## Контрольные карты и границы сравнения

- Ranked `7091e07305aab0e1e85f4c292c97750d138a9e4b/Expert/Standard`.
- Unranked `a8587d0c94955b4d3e8bf4a699b16eb94a2b4b8a/Expert/Standard`. Изначально карта была разведочной. На 1.40.8 эксперимент подтвердил рассчитанные значения для собственной сессии. Соответствие надписи в оригинальном BL отдельно не проверялось.

## Runtime и результаты

| Проверка | 1.44.1, PID 8528 | 1.40.8, PID 32068 |
| --- | --- | --- |
| Game Platform Consumer | Passed, один вызов | Passed, один вызов |
| Independent BL Authentication | Passed, POST 200, своя cookie | Passed, POST 200, своя cookie |
| Session Identity | Verified, GET 200 | Verified, GET 200 |
| Ranked | Обе стороны HTTP 200, совпали рейтинги и модификаторы | Обе стороны HTTP 200, совпали рейтинги и модификаторы |
| Subscriber Metadata | Not Tested: были отправлены оба GET. Первая версия parser остановилась на JSON null объекта модификаторов до публикации сравнения | Passed: обе стороны HTTP 200, статус 0, появились рассчитанные значения и рейтинги скоростных модификаторов |
| Original Clients Coexistence | Штатный вход до эксперимента, повторных входов и новых признаков ошибок в логе не обнаружено. Функциональное открытие оригинальных таблиц после эксперимента не проверялось | Те же наблюдения |
| Independence Without BL/SS | Static Only | Static Only |
| Выход | Supervisor completed, exit 0 | Supervisor completed, exit 0 |

На 1.44.1 лимит авторизации уже был исчерпан, поэтому повтор не запускали. Исправление parser и тест на JSON null вошли в сборку 1.40.8. Результаты 1.44.1 нельзя трактовать как скрытый или нерассчитанный рейтинг.

SHA-256 фактически загруженного BoardX.AuthResearch.dll по inventory supervisor. 1.44.1 — `AD648B0AF04F14809D6EDBA1046E8BA3173B87CFAE41FA54835E382B0174659C`. 1.40.8 — `89DD7FB77D41AB9BF103BF92B457D9ACFB73E66D232A233503763E28944F8AE4`.

| Контроль и режим | Stars | Tech | Acc | Pass |
| --- | --- | --- | --- | --- |
| Ranked, оба режима и обе версии | 8.469166 | 4.355116 | 10.09296 | 7.1053724 |
| Unranked 1.40.8, anonymous | null | null | null | null |
| Unranked 1.40.8, authenticated | 5.358686 | 3.7111237 | 6.0274262 | 1.9052992 |

Для Unranked 1.40.8 anonymous объект рейтингов скоростей отсутствовал. В authenticated ответе Stars для Slower/Faster/Super Fast составили 5.0054426 / 5.727229 / 6.3639326, в каждом наборе присутствовали Tech, Acc и Pass. Соответствующие значения `modifierValues` одинаковы в двух ответах: −0.3 / 0.2 / 0.36. Статус карты остался Unranked. Доступность звёзд не меняет PP eligibility.

Фактический бюджет BL — 14 HTTP, из них два анонимных preflight и по шесть на игровой запуск. Выполнены два запуска, два вызова provider и два POST login. Офлайн прошли 588 тестов, включая 10 новых случаев для маршрутов, redirects, User-Agent, однократного login, cancellation перед отправкой, точной identity и parser метаданных. Timeout и cancellation во время реальной Steam операции, поздний ответ и Soft Restart отдельно не упражнялись.

После обоих запусков удалён probe, стандартные run-once requests исчерпаны, Pending пуст, игровых процессов нет. SHA-256 оригинальных BL/SS совпали с Research V. BoardX 0.21.4.0 подтверждён в обеих установках. Сырые игровые журналы остались локально. В копиях итоговых логов поиск типовых шаблонов ticket, cookies и authorization headers совпадений не дал. В Git входят только код, тесты и документированные обезличенные агрегаты.

## Архитектура после исследования

Минимальный вариант 0.22.0 использует version-specific адаптер игрового provider и собственный владелец read-only HTTP-сессии. После проверки identity сессия привязывается к identity и session generation. Capability и приватные качества карты хранятся в RAM отдельно от публичного персистентного кеша. Normal, Shadow, Handoff, смена карты и наведение используют текущую сессию. Enabled Off, Gameplay, Replay и выход из меню отменяют работу. При смене identity, Soft Restart, истечении сессии или Dispose состояние и приватные данные сбрасываются локально. Эти lifecycle переходы и безопасная политика повторного входа требуют отдельной production-проверки.
