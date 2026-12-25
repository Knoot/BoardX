# ScoreSaber Authentication Research I

## Решение для владельца

**NO-GO для собственной SS Game Session и следующего авторизованного API-исследования на 1.44.1 и 1.40.8.** Завершены статическая проверка, ограниченный анонимный baseline и синтетический run-once. Оператору ScoreSaber нужен ответ о допуске независимого клиента, а владельцу игрового provider — о безопасном способе получения proof для каждой версии. Подготовлен [текст для оператора](#вопрос-оператору-scoresaber), который можно отправить отдельно. До ответа действий в игре не требуется.

На `includePlayerScore=true` без сессии получен HTTP 401. Источник `playerScore.rank` в клиенте установлен, семантика ранга внутри выборки открыта. Установленный SS 3.5.4 на 1.44.1 также потерял точку публикации, которую ищет текущий наблюдатель BoardX. Для пассивного сценария на этой версии доступно ручное наблюдение штатной таблицы при разрешённом запуске.

Проверка от **25.12.2026**. База `cef0dce77c34a6342ab95188a453e5febefb6d6a`, BoardX `0.26.4`, Windows Steam PCVR. В начале работы имелось изменение `tools/Pack-BoardX.ps1`. Исследование добавлено в `docs/research` отдельными файлами. Код, версия, обычные запросы, BL auth, кеши, Personal/You, Friends, Scope и Context Handoff production BoardX сохранены.

## R1. Контракты и доказательства

| Аспект | Подтверждено | Граница вывода |
|---|---|---|
| **A. Game Auth** | OpenAPI описывает `POST /api/v2/game/auth`: Steam `at=0`, обязательные `playerId` и `nonce`, опциональные `name` и `friends`. Успешный ответ требует `sessionId` и `key`. Оригинальный SS 3.4.2 передаёт proof штатного provider в `nonce` и CSV друзей Steam. В 3.5.4 IL подтверждает цепочку `GetAuthToken` / `GetFriendUserIds` → `GameAuthenticationRequest` → `AuthenticateGame`. Поля Upload Trust описаны отдельно от обязательного proof exchange. [API, SS342, SS354] | Нет подтверждения независимого read-only клиента без Upload Trust, правил регистрации/атрибуции, принимаемых AppID и audience для такого клиента. Опциональность полей в OpenAPI не устанавливает серверный допуск. [Valve, Research I] |
| **B. Сосуществование и Friends** | Документирован CSV, для `friends` указан default `""`. В штатном SS 3.4.2 источник Steam Friends найден в IL на обеих версиях. В установленном 3.5.4 сохранена пара `GetFriendCount(All)` / `GetFriendByIndex(Immediate)`. Старые восемь Friends-сравнений дали одинаковые строки, их порядок и rank с Legacy в узких контекстах. [API, SS354, Friends II] | Эффект absent/empty/changed `friends`, место хранения snapshot, merge/replace, follows/linked IDs, вытеснение второй сессией, expiry/renewal/revoke и восстановление неизвестны. Чтение Steam Immediate и штатная готовность HTTP-сессий этих вопросов не закрывают. |
| **C. OAuth** | Схема содержит authorize-info/approve с PKCE S256, точный зарегистрированный redirect URI, token exchange и `userinfo`. `client_secret` в схеме token необязателен. Опубликованные scopes регистрации — `identity`, `identity.providers`. Последний даёт provider bindings в OAuth `userinfo`. Публичная схема `GET /api/v2/auth/token` описывает веб-токен в разделе Authentication. Оператор объявил режим одобрения приложений. Официальный пример использует secret и localhost web server. [API, OAuth] | Нет подтверждённых native public/loopback без секрета, scores/pivot/`playerScore` scope или признания OAuth bearer в качестве Game Session. Если оператор даст native flow и read-only scope, OAuth предпочтительно проверить первым: ему не нужен вызов игрового Steam proof и передача игрового Friends snapshot. |
| **D. Анонимные и персональные GET** | На hash+mode+difficulty endpoint OpenAPI описывает nullable `playerScore` и `includePlayerScore`. У описанного маршрута по leaderboard ID этих полей нет. `pivot=player` центрирует выдачу вокруг авторизованного viewer, `pivot=friends` ограничивает её друзьями. `scope=country` относится к стране viewer, `scope=region` к региону, явные country codes задают фильтр. Публичный `/api/v2/players/{id}/scores/hash/{hash}/{mode}/{difficulty}` запрашивает результат указанного игрока. На контрольной карте свежий анонимный `includePlayerScore=true` получил 401. [API, Baseline, BoardX API] | `playerScore.rank` в схеме просто число. Успех публичного GET с явным ID не доказывает identity сессии или scoped rank. Фактический ответ `pivot=player` без сессии в этом прогоне не проверялся. |
| **E. Разделение провайдеров и identity** | BoardX BL имеет свой `BeatLeaderAuthentication`, отдельный cookie transport и верификацию через BL `/user/id`. SS в BoardX остаётся публичным v2 + legacy Friends. Оригинальный SS 3.4.2 заполняет `GameSession.PlayerId` из входного ID. SS OpenAPI описывает возвращаемый `playerId` Game Auth для device-code. [SS342, API, BL, BoardX API] | Для Steam нужен разрешённый session-bound read-only identity сигнал с точным соответствием текущему Steam ID либо документированному linked provider. Входной `playerId`, совпадение имени, непустые ключи, публичный профиль и веб OAuth `userinfo` отдельно от Game Session этого не подтверждают. Результаты BL Research VI применимы к BL. |

### Gate по версии игры

| Gate | 1.44.1 | 1.40.8 |
|---|---|---|
| **A. Platform safety** | **Insufficient Evidence.** Main-menu DI `IPlatform` → `user.GetAccessTokenAsync()` на Unity thread. Игровые `PlatformUser` и Steam provider владеют общей операцией, кешем и handle. Предыдущее IL показывает фиксированное назначение `oculus-xplat-backend` и отсутствие корреляции callback по handle. SHA256 платформенной DLL совпадает. Штатный SS использует этот путь. Допуск дополнительного consumer и отсутствие побочного вызова либо инвалидации не установлены. | **Blocked для доступного пути.** `IPlatformUserModel.GetUserAuthToken()` выпускает новый Steam web ticket с null identity, штатный callback не фильтрует completion по handle, а возвращаемый handle отбрасывается игрой. Конкуренцию с `GetUserAuthToken` оригинальных BL/SS и BL BoardX задержка в меню не исключает. Нужен поддерживаемый механизм изоляции/арбитража у владельца platform. |
| **B. Разрешение SS** | **Blocked.** Нужен допуск BoardX к собственному read-only exchange, включая применимость proof `oculus-xplat-backend`, требования к Steam AppID и регистрацию. | **Blocked.** Нужен тот же допуск с отдельным подтверждением proof, который выдаёт модель 1.40.8. |
| **C. Identity, Friends, coexistence** | **Insufficient Evidence.** Нет Steam session-bound identity контракта, гарантий parallel session, snapshot isolation/omission или данных о влиянии на официальный SS 3.5.4. | **Insufficient Evidence.** Те же пробелы для SS 3.4.2. Историческое сравнение Friends выполнялось с оригинальной сессией и анонимным legacy filter. |
| **Live решение** | **Blocked.** `0` дополнительных Steam proof, `0` Game Auth POST, `0` авторизованных GET. | **Blocked.** Те же фактические счётчики. |

[Исходное IL](steam-authentication/il-evidence.txt) · [BL Research IV](bl-steam-authentication-iv.md) · [BL Research V](bl-steam-authentication-v.md) · [BL Research VI](bl-steam-authentication-vi.md) · [Документация Valve](https://partner.steamgames.com/doc/api/ISteamUser#GetAuthTicketForWebApi).

### Установленные сборки и текущий официальный клиент

| Артефакт | 1.44.1 SHA-256 | 1.40.8 SHA-256 |
|---|---|---|
| `ScoreSaber.dll` | `6ABD900606E5E851E877280C5690922684F888AC95C24D1653A87B24F47B514F` | `3992353D7A71B3A8B13BDC63F6905F3CE6337F8FFF423352657A03D19A331BC7` |
| `BeatLeader.dll` | `0192324D8E88848E73A3CFC0ED4CC21A89A7C42E7271FD9778D661C5BB5E3081` | `12BCB5B28C9F3376D9442B27105C023A8325A509BD8DE7462328C5DC684D4840` |
| Steam provider DLL | `0893E79D29ED2CE3CDA224084EE2E5FD14A2D49EC23EF79671A39395C754033A` | `7C9F1B976085BF9922F64AED8F78402BA2B1B6E7E925090D4200DA29AE545286` |
| Активная `BoardX.dll` | `853F0DCA81012AEC2C2BD9637931F8A1872323D679BB592C3DDB2173D6E1E7DF` | `CB82109741D29A8CEA76EB04BEA20F5396D97F4CABF0E520C476AE9BF6986721` |

- **1.44.1**. Steam provider `OculusStudios.Platform.Steam.dll`. SS `3.5.4.0`, MVID `27faeb3b-3caa-4db1-a27f-0097a1110be9`, informational revision `1868927ef0052fc8cd67bb19b557bdd95c017c10`. SHA изменился относительно Friends II. Целевой IL сверил цепочку Steam proof, Friends input, `GetIncludePlayerScore`, передачу собственного score в snapshot и `get_Rank` → `MapScore` → `set_Rank`. Тип `LeaderboardPresentationController`, на который нацелен `ScoreSaberObserver.Attach`, отсутствует в этой DLL. Имеется `LeaderboardScreenSession.StateChanged` с `LeaderboardScreenState`. Это изменение статического контракта Shadow 0.26.4 для этой DLL. Приёмка игры и изменение Shadow за рамками этапа.
- **1.40.8**. Steam provider `Platforms.PC.Steam.dll`. SS `3.4.2.0`, MVID `7a9ca17f-a351-415a-8dfd-45b421c8dbe4`, informational revision `9b90ec327cb902423d180d6d9a8b6d8ba89d06b7`. SHA SS, BL и platform совпадают с сохранёнными отпечатками. Переиспользованы их IL и [инвентаризация](steam-authentication/assemblies.txt).
- **Upstream от 23.12.2026**. В `1a202f0b46def6d2086df80788ec0ead266fd91a` `GetIncludePlayerScore` выдаёт `true` при `session.IsAuthenticated`. `GetLeaderboardPivot` и `GetLeaderboardScope` разделяют `AroundPlayer`/Friends и Country/Region/Countries. `GeneratedModelMapper.ToDomain(LeaderboardScoresResponsePlayerScore)` передаёт `source.Rank` в `MapScore`. Эти наблюдения описывают сериализацию и отображение клиента.

### Анонимный baseline

Контрольная карта Resonation, `9102a2152ed870745006858ea037818f6a1eae81`, `SoloStandard/9`, запросы к точному HTTPS origin `scoresaber.com`. Отдельный клиент с атрибуцией BoardX, без authentication/cookies, redirects и повторов. Последовательные GET с интервалом 1 с, timeout 12 с, предел тела 2 МиБ, остановка при первом отказе. `401` завершил всю последовательность. Объём — длина прочитанного тела ответа.

| Запрос | HTTP | Наблюдение |
|---|---|---|
| `/api/v2/leaderboards/hash/{hash}/SoloStandard/9` | `200` | ID `301388` совпал, 875 байт, 187 мс |
| Тот же hash/difficulty + `/scores?page=1&limit=1&includePlayerScore=true` | `401` | 172 мс, `Retry-After` отсутствовал, тело ошибки пропущено |
| Явный публичный ID из контрольной строки, `pivot=player`, country variant | Not Tested | Текущая серия остановлена после `401`. Сохранённые исторические public scores/Personal GET и публичная схема используются для различения маршрутов. |

Расход live API — **2 из 8 GET**, отдельно **1 GET** HTML OpenAPI `200` (также **3 из 8**, если считать запрос документации). Первая попытка получить документацию из ограниченного процесса завершилась ошибкой DNS до HTTP. Публичный снимок получен после одобренного чтения. Остальные обращения к публичным исходникам не использовали ScoreSaber API. Это контроль формы доступа на одной карте, без сравнения среднего времени ответа.

### Вопрос оператору ScoreSaber

> Hi! Can BoardX, an independent Steam Beat Saber leaderboard mod, open a separate read-only ScoreSaber Game Session without Upload Trust? What registration and game-owned Steam proof audience/AppID are supported for Beat Saber 1.44.1 and 1.40.8?
>
> Which read-only response can verify the Steam identity bound to that session, including linked accounts? Can the session coexist with the official client, and what happens to the account or session Friends snapshot when the field is omitted, empty, or changed? Please confirm the expiry rules and which leaderboard GETs are supported.
>
> If Game Auth is reserved for the official client, is there an approved native OAuth PKCE flow without a client secret, with access to viewer `playerScore` and the Country/Friends selections?

Черновик. Для Gate A отдельно нужна гарантия от владельца игрового provider по дополнительному consumer, ownership, пересечению и корректной отмене на каждой версии. Для live Steam proof требуются и серверный допуск SS, и гарантия владельца platform. Если доступна только OAuth identity, авторизованный `playerScore` и Friends остаются открытыми.

## R2. Синтетический run-once

Отдельный [проект BoardX.SSAuthResearch](ss-authentication-i/BoardX.SSAuthResearch.csproj) на .NET 10, без ссылок на игру/production и без HTTP, Steam, чтения IPC или загрузки BSIPA. `blocked` запускает режим с закрытым gate. `self-test` открывает gate только внутри тестов с mock proof/ответами. Две типизированные операции — `VerifySession` и `ReadOwnScoreFromLeaderboard`. Второй сценарий привязан к одной контрольной карте. Ни CLI, ни JSON manifest модели не принимают URL, заголовки, payload, приватные ID или режим открытия live gate.

```powershell
dotnet run --project docs/research/ss-authentication-i -c Release -- self-test
dotnet run --project docs/research/ss-authentication-i -c Release --no-build -- blocked
```

Последовательность модели — строгий JSON в памяти → однократная фиксация `runId` → gate, готовность, cooldown → mock proof → mock auth → mock session-bound identity → опциональный mock Own Score. Жизнь поколения ограничена исходным меню/владельцем. При смене состояния либо тайм-ауте ожидание прекращается. Запоздалый ответ mock provider не возобновляет запуск. Тестированная allowlist представляет ровно один auth POST, один анонимный scores GET и один Own Score GET. У identity пока только mock-операция: реальный маршрут неизвестен. Отчёт выполнения состоит из исхода, elapsed, двух признаков успешной верификации. Исключение, тело и synthetic subject из результата исключены. У приложения нет постоянного manifest, IPC, долговременной регистрации `runId` или игрового артефакта. Replay guard относится к одному экземпляру модели.

### Ограничения будущего игрового адаптера

- При допуске — отдельная opt-in DLL с ID `BoardX.SSAuthResearch`, привязанная к версии игры. `LocalPlayerSource` задаёт подтверждённую Steam identity через menu DI. Вызов игрового provider выполняется на Unity main thread с безопасным для конкретной версии механизмом. PoC владеет только своим ожиданием и запросами. Вход в gameplay/replay, смена account, menu destruction, disable или Soft Restart закрывают локальную сессию и поколение. Повторно проверять тот же Steam аккаунт и generation перед каждым отправлением и публикацией. Все материалы proof/session и sensitive response хранятся только в RAM игрового процесса.
- CLI/supervisor передаёт однократный manifest с `runId`, сроком, версией игры, PID и типизированной операцией, карта выбирается из согласованной allowlist. Manifest одноразово захватывается атомарно с marker внутри выделенного локального каталога запуска. Перед принятием результата сверять run ID, PID, версию игры, MVID и SHA-256 загруженной DLL. Пригоден каркас [BSTestRunner из Research VI](bl-authentication-vi/run.ps1) без изменения BSTestRunner. Результат публикуется одним атомарным агрегатом без raw JSON, IDs и error body.
- Отдельный SS session owner и отдельный HTTPS handler с exact origin и отключёнными redirect/cookies/default credentials, без повторов и фоновых запросов. Нужные session headers добавляются только на согласованные GET конкретной собственной сессии. Публичный handler с отдельным состоянием без credentials. Предел ответа не выше production 2 МиБ, короткая отменяемая deadline, учёт действующего provider cooldown и `Retry-After`, отсутствие обхода rate limit. При 401/403/429, redirect, timeout, mismatch, неожиданном логине или изменении штатных таблиц остановиться, отпустить собственную сессию в RAM. Server logout/revoke не вызывается.
- Own Score сопоставляется с известным уже существующим результатом. Сначала утверждённый identity GET, потом запрос к точно подтверждённым map/hash/difficulty/mode/realm. Сверить в RAM владельца и score ID с публичным эталоном. `playerScore` absent/null — отдельный исход, успешный non-null — только capability для этого контекста. Если согласованного источника exact identity или эталона нет, выполнение останавливается до GET соответствующего этапа.

## R3. План и проверка

После прохождения Gates A/B/C и отдельного согласия владельца начать с 1.44.1. На 1.40.8 требуется самостоятельный допуск и отдельный сеанс. Одновременно игры не запускать. Верхняя граница на версию — `1` proof, `1` Game Auth POST, `3` авторизованных GET, `2` публичных GET для контроля. Целевой сценарий — один identity GET и один Own Score GET. Любой дополнительный прогон согласовывается отдельно.

1. Владелец открывает оригинальные BL/SS и SS Friends на знакомой Standard-карте с существующим собственным результатом. Зафиксировать обезличенные counts/order/You, карту, realm, Hide NA и штатную готовность. При необходимости владелец может указать публичный профиль или карту. Для резервной пассивной проверки достаточно наблюдать штатный экран и существующий результат, без вызовов PoC, новых запросов от инструмента или чтения session state. На 1.44.1 автоматический захват потребует отдельной проверки события публикации 3.5.4.
2. В подтверждённом MainMenu однократно принять согласованный manifest. Проверить свой live exchange, identity и один read-only score. Оригинальные таблицы могут быть затронуты ошибкой изоляции, поэтому после прогона владелец снова проверяет исходные BL, SS и SS Friends в том же контексте. Ошибка, вход заново либо смена состава в сравниваемом контексте приводят к STOP.
3. После разрешённого прогона штатно выйти, убрать только созданные для исследования DLL/Pending/manifest/results по точным путям и сверить SHA-256 исходных модов до/после. Teardown в игре по возможности наблюдать в том же сеансе без повторного proof или auth.

| Проверка | Статус | Результат и граница |
|---|---|---|
| Публичная документация и installed IL | Static Verified | OpenAPI 3.0.0, API 2.0. Новая SS 3.5.4 проверена по точечным сигнатурам, старые отпечатки и агрегаты переиспользованы. |
| Map ID и anonymous `includePlayerScore` | Passed | `200` и `401` соответственно на контрольном hash. `pivot=player`, новый explicit-country GET и повторный direct Personal — Not Tested после остановки. |
| Офлайн BoardX | Passed | 780 из 780 тестов. Live smoke исключены фильтром, чтобы сохранить квоту. |
| Release 1.44.1 / 1.40.8 | Passed | Сборки последовательно с DLL установок. На 1.44.1 — четыре предупреждения CS0618 в `BoardLeaderboard.cs` / `BoardTable.cs`, на 1.40.8 — ноль. Обе без ошибок. |
| Mock transport и run-once | Passed | 97 проверок. Gate/readiness/cooldown без вызовов, строгий manifest, точная allowlist, остановка без повторов на 3xx/401/403/429 и других ошибках, identity mismatch, некорректные или пропущенные поля, malformed JSON, cap, отмена, late replies, смена menu generation/owner/mode, duplicate и budget. Реальные headers, streaming cap, cancellable HTTP и файловый claim остаются для live-адаптера. |
| Live provider, SS Game Auth и read-only GET | Blocked | Gates A/B/C. Нулевой auth budget, игра не запускалась, passive runtime, Steam lifecycle, read-only capability, coexistence, live identity и expiry остаются Not Tested. |
| Deployment/cleanup | Passed | SHA-256 активных BoardX/BL/SS совпали до и после. `BoardX.SSAuthResearch.dll` отсутствует в `Plugins` и `IPA/Pending/Plugins` обеих установок. Имеющийся `IPA/Pending/Plugins/BoardX.dll` 1.40.8 с SHA `C147BC68114D0FF0C11C863686B7B8EF025936EB42D7388178E534F42BBEB738` сохранён. В установках ничего не создано. |

```powershell
dotnet test tests/BoardX.Tests/BoardX.Tests.csproj -c Release --no-restore --filter 'FullyQualifiedName!~Live'
dotnet build src/BoardX -c Release --no-restore -p:GameVersion=1.44.1 -p:GameRoot='<установка 1.44.1>' -p:NuGetAudit=false
dotnet build src/BoardX -c Release --no-restore -p:GameVersion=1.40.8 -p:GameRoot='<установка 1.40.8>' -p:NuGetAudit=false
```

## Вопросы для SS API Research II

После live GO для конкретной версии сравнить `playerScore.rank`, глобальный rank из публичного Personal и фактический ordinal в согласованной выборке по совместимым map/realm/filter/sort и одинаковому score ID. Раздельно проверить `scope=country` для viewer, явный country code и `pivot=friends`. Нужны совпадение realm и Hide NA, ties, переходы страниц, результат владельца вне запрошенной страницы, карта без результата и отсутствие You в фильтре. Исследование Friends II сравнивало rank **строк страницы**. Для отдельного `playerScore` probe сравнивал наличие и `Score ID`/значение без проверки rank. [Probe](authentication-ii/probe/Probe.cs) · [Friends II](authentication-research-ii.md).

Возможное сокращение запросов — получение результата You с обычной страницы, когда собственный результат вне текущего блока. Полезность для You требует доказанного position contract. Замена Legacy Friends требует отдельного подтверждения membership, totals/order/ties, ordinal, realm/Hide NA, пагинации и устойчивого поведения на отказе. После этого сравнить число запросов, размеры ответа, latency и кеширование. Текущий публичный SS pipeline и резерв через штатные публикации используются в пределах уже проверенных контрактов.

## Источники

- **API** — [ScoreSaber API v2](https://scoresaber.com/api/docs/), снимок Scalar HTML от 25.12.2026, SHA-256 `39290494BA7480BC41348618E6EF4A46916E253DC600E139DAF3F74A00945B2E`. Контракты просмотрены из embedded OpenAPI. Сохранённый [ранний снимок контрактов](steam-authentication/public-contracts.json) от 14.12.2026 и [агрегаты](steam-authentication/public-probe-results.json) используются отдельно от свежих GET.
- **SS342 / SS354** — [SS 3.4.2 по informational SHA](https://github.com/ScoreSaber/pc-mod/tree/9b90ec327cb902423d180d6d9a8b6d8ba89d06b7), [SS 3.5.4 по informational SHA](https://github.com/ScoreSaber/pc-mod/tree/1868927ef0052fc8cd67bb19b557bdd95c017c10). Для 3.5.4 источник выводов — локальный Mono.Cecil, выборочные вызовы и сигнатуры без чтения runtime объектов. Свежий upstream прочитан по SHA отдельно. [API client, строки 396–421](https://github.com/ScoreSaber/pc-mod/blob/1a202f0b46def6d2086df80788ec0ead266fd91a/src/Core/Api/ScoreSaberApiClient.cs#L396-L421) · [Mapper, строки 68–79](https://github.com/ScoreSaber/pc-mod/blob/1a202f0b46def6d2086df80788ec0ead266fd91a/src/Core/Api/GeneratedModelMapper.cs#L68-L79).
- **OAuth** — официальное [объявление ScoreSaber](https://www.patreon.com/scoresaber/posts/scoresaber-2-in-160936135), прочитано 25.12.2026. Пример рассмотрен в предыдущем этапе по [developer-resources `a21bdc0`](https://github.com/ScoreSaber/developer-resources/tree/a21bdc00ed945c0fbc0bda353c02300637c9b186/oauth-example) и [сохранённой ссылке Research II](authentication-research-ii.md#17-источники-и-доказательная-база).
- **Valve** — публичные правила про ticket audience и собственника handle, сверены 25.12.2026. [ISteamUser](https://partner.steamgames.com/doc/api/ISteamUser#GetAuthTicketForWebApi) · [Authentication and Ownership](https://partner.steamgames.com/doc/features/auth).
- **Friends II / Legacy** — [Research II](authentication-research-ii.md), [агрегаты 1.44.1](authentication-ii/game-1.44.1-aggregates.json), [агрегаты 1.40.8](authentication-ii/game-1.40.8-aggregates.json), [операторские черновики](authentication-ii/operator-messages.md), [исследование Legacy](ss-friends-legacy-compatibility.md), [реализованный Friends](../scoresaber-friends.md).
- **Research I / BL / BoardX API** — [предыдущее Steam исследование](independent-steam-authentication.md), [авторизация BL](../bl-authentication.md), [REST-контракты](../api-contracts.md), [handoff](../handoff-reliability.md), [выборки/Shadow](../scopes-shadow.md), [спецификация BoardX](../../BoardX_SPEC.md).
