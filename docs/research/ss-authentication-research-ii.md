# ScoreSaber Authentication Research II

## Решение для владельца

**1.44.1 — Pass, экспериментальный GO к отдельному SS API Research. 1.40.8 — Not Tested.** В единственном прогоне Game Auth вернул `201`, Global GET вернул `200`. На **Gee, Hard / Standard**, realm 1, совпали viewer ID, Score ID и modified score с публичным эталоном. Global rank `158` в обоих ответах. Владелец подтвердил работоспособность оригинальных BL, SS Global, SS Friends и BoardX до и после. Локальное множество Steam Friends совпало, временные файлы прогона удалены, хеши штатных DLL сохранены. [Обезличенные результаты](ss-authentication-ii/runtime-1.44.1.json).

Работа от **25.12.2026**, BoardX `0.26.4`, ревизия `cef0dce77c34a6342ab95188a453e5febefb6d6a`. Изменение `tools/Pack-BoardX.ps1` и файлы [Research I](ss-authentication-research-i.md) существовали до начала. Исследование отделено от `src` и `tests`. Production авторизация BL, анонимный SS Friends, Shadow и Context Handoff сохранены.

### Действия в VR, выполненные владельцем

1. Запустить Steam на текущем аккаунте и Beat Saber 1.44.1 привычным способом. В главном меню сообщить о готовности. Supervisor сверяет единственный PID, точную установку и SHA загруженного артефакта на диске и записывает одноразовый manifest. Игровой мод затем верифицирует MVID, собственный SHA-256, PID и срок.
2. Открыть Mod Settings → **ScoreSaber Auth Research II** → **Prepare public score reference**. После двух публичных GET раздел показывает выбранную карту, сложность и realm. При ошибке сообщить её короткий статус и прекратить проверку.
3. В Solo открыть карту, выбрать Standard и нужную сложность. Проверить оригинальные BL, SS Global, SS Friends и BoardX. Запомнить выбранный realm и Hide NA, число видимых строк, порядок и наличие You. Имена, IDs и фотографии таблицы для отчёта не нужны. Только при успешной проверке вернуться в исследовательский раздел и один раз нажать **Tables checked: run once**.
4. После `Viewer matched` повторно открыть те же таблицы в том же контексте и сообщить, сохранились ли вход, число строк, порядок и You. Нажать **Recheck Steam Friends after the run**. При ошибке использовать **Stop** и сообщить короткий статус. Закрыть игру штатно, когда supervisor получит итог.

Выбран минимальный опыт с одной проверкой Global после обмена. Необязательные Country/Friends GET исключены из allowlist этого артефакта. Ранжирование внутри Country/Friends остаётся отдельным исследованием.

## Предварительные условия и остаточный риск

Условия Research I пересмотрены для одного согласованного прогона с собственным аккаунтом на 1.44.1. Отсутствие ответа оператора и абсолютных гарантий не является отдельной причиной остановки. Публичная схема содержит обычный Steam `at=0` с обязательными `playerId`, `nonce` и ответом `sessionId`, `key`. `friends` опционален в схеме с default `""` и заполняется реальным CSV при опыте. Upload Trust и поля идентификации официальной сборки относятся к отдельному контракту. В просмотренных материалах не найден явный запрет описанного read-only опыта на собственном аккаунте. Это наблюдение ограничено публичной документацией и правилами. [API v2](https://scoresaber.com/api/docs/) · [Правила SS](https://wiki.scoresaber.com/rules.html).

| Проверка | Статус | Основание |
|---|---|---|
| 1.44.1, известная сборка и provider | Pass, static | Установлены BoardX `0.26.4`, SS `3.5.4.0`, BL `0.10.666`. SHA-256 активных DLL совпадают с Research I. В целевом IL подтверждены вызов `IPlatform.user.GetAccessTokenAsync`, `PlayersFeatureInstaller.BindInterfacesAndSelfTo<GamePlatformAdapter>` и заголовки `x-session-id` / `x-session-key` на hash-route GET. |
| Обычный Steam Game Auth и read-only маршруты | Pass, static | OpenAPI 3.0.0/API 2.0 от 25.12.2026, SHA-256 снимка HTML `97895E7ED9FFFD17FD003239EE728FBD8B4992192F3399D12862EB709B4222C6`. Для listing подтверждены `sort=top`, `personalBest`, `limit`; для Personal и Global допустим `realmId`; `includePlayerScore` есть у hash-route. Фактическую поддержку explicit realm проверяет Personal до proof. |
| 1.44.1 Steam, главное меню, текущая identity и штатные таблицы | Pass | Steam и один процесс нужной установки подтверждены supervisor. Владелец подтвердил главное меню и работу оригинальных таблиц и BoardX перед запуском. Подготовка и run-once прошли с game-owned Valve identity, равной SteamID. |
| Выбранная карта и reference score | Pass | Из публичных personal best выбрана Gee, Hard / Standard, hash `bf6650ecd26f885fc78efe56fd29468796bc0b35`, leaderboard `841160`, realm `1`. Прямой Personal GET в том же контексте подтвердил exact Steam ID и существующий результат, Global rank `158`. Score ID и значение сохранены только в RAM игры. |
| Friends input | Pass | Menu DI вернул штатный `IPlatformFriendsProvider`. Результат с удалением `0` совпал с отдельным локальным `Immediate/Immediate` readout. Равенство множеств и стабильность подтверждены перед proof и перед POST. Отправлены 9 друзей в порядке штатного provider. Состав остаётся только в RAM игры. |
| Snapshot semantics, callback overlap, expiry/renewal | Residual Risk | Пауза 2 с после ручной готовности и чтения друзей снижает вероятность пересечения. Полный контракт параллельного использования и изоляции сессий неизвестен. Локальный teardown не вызывает отзыв на сервере. |
| 1.40.8 | Not Tested, самостоятельный gate | Текущая авторизация не согласована. Штатный `GetUserAuthToken()` выписывает новый web ticket с некоррелированным callback и отбрасывает handle. Перед отдельным опытом нужен безопасный provider/арбитраж для этой версии и отдельный допуск владельца. Согласие на 1.44.1 к ней не переносится. |

Использованы [предыдущие Steam IL и контракты](independent-steam-authentication.md), [BL Research IV](bl-steam-authentication-iv.md), [V](bl-steam-authentication-v.md), [VI](bl-steam-authentication-vi.md), [production BL](../bl-authentication.md) и [REST](../api-contracts.md). [Исследование Friends II](authentication-research-ii.md) сравнивало ranks строк и идентичность отдельного You по score, а не его rank. [Legacy Friends study](ss-friends-legacy-compatibility.md) и [реализация BoardX](../scoresaber-friends.md) остаются исторической базой по membership, scope и кешу.

## Изоляция и бюджет

`BoardX.SSAuthResearch` — BSIPA DLL .NET Standard 2.1, отдельная от .NET 10 модели Research I. В обычном меню есть только неактивный раздел настроек. Manifest привязан к одной операции, процессу, MVID/SHA DLL и UTC-окну до 15 минут. Manifest захватывается атомарно и повторно не используется. В режиме игры отсутствуют listener, передача заголовков/произвольного URL и запись credentials. В процессе наблюдаются смена меню и Steam identity. При переходе, отмене или тайм-ауте прекращается собственное ожидание без отмены общей Steam Task.

Два публичных GET в подготовке, один proof, один POST и один Global GET в опыте. Отдельные HTTP-клиенты, точный HTTPS origin, redirects/default credentials/cookies выключены. Заголовки SS добавляются только к Global GET. У каждого запроса предел 10 с и 2 МиБ, при 429 учитывается Retry-After с fallback 30 с. Любой отказ останавливает соответствующую попытку без recovery. Штатные запросы модов не входят в эти счётчики и отдельно не перехватываются.

Ответ об успешном обмене отделён от `playerScore`. Для viewer match требуются exact ID владельца, ID скора и modified score из Personal на том же hash/difficulty/mode/realm. Публичный и viewer rank пишутся только при соответствующей верификации. Проверка Steam-list после прогона подтверждает лишь неизменность локального множества. Функциональное сосуществование требует отдельных наблюдений оригинальных BL/SS/Friends владельцем.

## Артефакты и фактический результат

| Артефакт 1.44.1 | MVID | SHA-256 |
|---|---|---|
| `ScoreSaber.dll` | `27faeb3b-3caa-4db1-a27f-0097a1110be9` | `6ABD900606E5E851E877280C5690922684F888AC95C24D1653A87B24F47B514F` |
| `OculusStudios.Platform.Steam.dll` | `567f213d-f172-4441-be1d-cceff1e439ec` | `0893E79D29ED2CE3CDA224084EE2E5FD14A2D49EC23EF79671A39395C754033A` |
| `OculusStudios.Platform.Core.dll` | `646c1b72-258d-4459-8872-c8b792a4decf` | `69EAA4D8EEFA22B051244BE7C41C3C8565BADD036CF09EA7F2F5ADCE539FD2DA` |
| `BeatLeader.dll` | `0be88962-0ba2-495c-80c5-418ad15078c1` | `0192324D8E88848E73A3CFC0ED4CC21A89A7C42E7271FD9778D661C5BB5E3081` |
| `BoardX.dll` | сохранённая production DLL | `853F0DCA81012AEC2C2BD9637931F8A1872323D679BB592C3DDB2173D6E1E7DF` |
| `BoardX.SSAuthResearch.dll` | `c0ff192c-0c58-4457-8d5d-2da43119d43b` | `320EF66B9DE6C38CAAB961947A21F936424E79538E193EA59672D0ED0B5B0D47` |

| Часть | Статус | Фактический результат |
|---|---|---|
| Research I synthetic | Passed | 97 из 97. |
| Research II offline | Passed | 60 проверок реального кода transport, typed manifest, exact routing, заголовков, budgets, response cap, malformed, read-only identity, неизменности Friends и caller-only отмены на mock handler. |
| Production offline | Passed | 780 из 780, explicit Live отключены фильтром. |
| Research DLL build 1.44.1 | Passed | 0 ошибок. MSB3277 о версиях `System.Net.Http` в netstandard и транзитивных игровых reference DLL. Загрузка и execution на Mono ещё не проверены. |
| BSIPA staging | Applied, manifest armed | Хеш доставленной DLL совпал до и после применения очереди. Защищённые BoardX/BL/SS на месте. На 1.40.8 сохранён прежний Pending `BoardX.dll` с SHA-256 `C147BC68114D0FF0C11C863686B7B8EF025936EB42D7388178E534F42BBEB738`. |
| Runtime public reference | Passed | Два публичных GET. Listing `200`, 329 мс, 38 492 байта. Personal `200`, 277 мс, 680 байт. |
| Proof, exchange, viewer | Passed | 1 game-owned proof, 1 Game Auth POST `201`, 984 мс, 100 байт, 1 Global GET `200`, 416 мс, 7 890 байт. Viewer ID, Score ID и modified score совпали, rank `158` в обоих ответах. |
| Original coexistence | Passed, observed context | Владелец повторно открыл таблицы и сообщил, что они работают. Неожиданный повторный вход или отказ не были сообщены. В SS Friends на выбранной карте до опыта другие друзья не имели результатов. Отдельные counts/order/You в оригинале численно не снимались. Провайдерский и локальный Steam readout совпали до POST и при повторной проверке, `9` друзей и `friendsStableAfter=true`. Работоспособность таблиц подтверждена для этого контекста, а изоляция server membership и повторный вход без явного UI сигнала остаются непроверенными. |
| Cleanup | Passed | Владелец штатно закрыл игру. Supervisor подтвердил выход процесса, удалил временную DLL и собственные manifest/claim/results из игрового каталога. SHA-256 активных BoardX/BL/SS и их Pending на 1.44.1 проверены. Временных credential files или listener модуль не создавал. |

```powershell
dotnet run --project docs/research/ss-authentication-i -c Release --no-restore -- self-test
dotnet run --project docs/research/ss-authentication-ii/offline -c Release -p:NuGetAudit=false
dotnet test tests/BoardX.Tests/BoardX.Tests.csproj -c Release --no-restore --filter 'FullyQualifiedName!~Live'
dotnet build docs/research/ss-authentication-ii -c Release -p:GameVersion=1.44.1 -p:GameRoot='<установка 1.44.1>' -p:NuGetAudit=false
```

Операции [supervisor](ss-authentication-ii/supervise.ps1) — `Stage`, `Arm`, `Read`, `Clean` с актуальным `GameRoot` и `ProbeDll`. Подход BSTestRunner использован для атомарного claim и корреляции, но его supervisor startup закрывает процесс и копирует игровой лог. Здесь нужен обычный ручной запуск PCVR для функциональной проверки, поэтому BSTestRunner не запускается и не меняется. Публикуются только разрешённые агрегаты без игровых логов, сессий и состава Friends.

**Граница GO.** Установлена возможность одного контролируемого входа и read-only чтения Global на 1.44.1. Следующее API-исследование требует отдельно согласованного сеанса. Проверять `playerScore.rank` относительно Global rank и фактического ordinal в Country и Friends, в том числе для многопагинных выборок, ties, Hide NA и You вне страницы. Production auth требует отдельных lifecycle, coexistence и identity gates, а 1.40.8 — независимого эксперимента с допустимым provider.
