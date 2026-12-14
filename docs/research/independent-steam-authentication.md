# BoardX — Independent Steam Authentication Research

Дата: 14 декабря 2026. База: BoardX 0.20.1, `aa7d8e5a276b012d4d404e4194ee66b03f457c94`.
Область: Steam, Beat Saber 1.40.8 и 1.44.1. Production-код, версия и установки не изменены.

## 1. Executive summary

**BL: собственная HTTP cookie-сессия технически предусмотрена исследованным серверным кодом.** Условие подписочных звёзд действительно проверяется на уже используемом BoardX endpoint. Однако разрешённость стороннего клиента на production и безопасное получение платформенного доказательства ещё требуют подтверждения. Нельзя считать найденную серверную реализацию договорённостью с оператором сервиса. [SRC-BLS, SRC-BLM; подтверждено исходниками]

**SS: независимую Game Authentication пока не следует реализовывать.** Клиент разделяет Game Session и Upload Trust, но срок, параллельность, разрешённость стороннего read-only клиента и побочные эффекты обновления Friends сервером не установлены. Авторизация в исследовании не выполнялась. [SRC-SS; подтверждено исходниками / не установлено]

**Точная семантика ScoreSaber Friends не установлена.** Источник клиентского списка найден в IL обеих установок: встроенный `Legato.Platform.GamePlatformAdapter`, далее Steam Friends. Это не доказывает равенства клиентского списка, переданного списка, серверных связей и результата `pivot=friends`. Есть дополнительная проблема: обе реализации считают элементы с `All`, а извлекают с `Immediate`. [IL-F; подтверждено IL установленной DLL]

**Anonymous Friends Filter доступен, но не признан полноценной альтернативой.** На двух публичных ID фильтрация работает, `total` относится к фильтрованной выборке, `rank` сохраняет глобальную позицию. Пустой `friends=` возвращает Global. Сравнения с оригинальной Friends-таблицей не было. [API-L; подтверждено публичным API]

**Отдельный собственный Steam ticket не равнозначен собственной HTTP-сессии.** В 1.40.8 игровой метод создаёт новый web ticket и теряет handle. В 1.44.1 игровой сервис кеширует ticket и владеет его отменой. Оба исследованных callback-обработчика не сопоставляют `m_hAuthTicket`; выпуск своего ticket способен затронуть чужой обработчик. Отсутствие проверки handle подтверждено статически; фактическое вмешательство в игре не проверялось. [IL-T; подтверждено IL / потенциальный риск]

| Вариант | BeatLeader | ScoreSaber |
|---|---|---|
| Independent Steam Authentication | Технический кандидат: собственная cookie-сессия через штатное платформенное доказательство; разрешение и lifecycle ещё открыты | Статический уровень; до ответа SS не выполнять Game Authentication |
| Original Client Integration | Публичный `WebRequestFactory.Send` существует; кандидат резервного адаптера, с ограничениями §4 | Исследованные session/API/query типы internal; согласованного read-only SDK не установлено |
| OAuth | Документирован confidential Authorization Code, нужен backend; для текущих ограничений не подходит | В актуальной схеме есть PKCE S256, но заявлены только `identity`, `identity.providers`; права Friends не установлены |
| Anonymous Friends Filter | Не относится к задаче BL | Рабочая фильтрация ID, эквивалентность Friends не доказана |

Рекомендация: разделить решения для провайдеров. Для BL сначала согласовать read-only ticket/cookie contract; для SS сначала получить серверный Friends contract и разрешённый способ доступа. Полноценный AuthProbe сейчас не нужен.

## 2. Фактические версии и контракты установленных DLL

Осмотрены файлы установок, а не загруженные в процесс объекты. Активную загрузку, содержимое pending-установки и поведение запущенной игры этот результат не доказывает. Сборки читались через Mono.Cecil без исполнения их кода. Полные SHA256 и MVID приведены в [assemblies.txt](steam-authentication/assemblies.txt); выбранные тела методов — в [il-evidence.txt](steam-authentication/il-evidence.txt). [подтверждено IL установленной DLL]

| Компонент | 1.40.8 | 1.44.1 |
|---|---|---|
| BeatLeader assembly/file | 0.10.666.0 / 0.10.666 | 0.10.666.0 / 0.10.666 |
| BL informational SHA | `fa7ce653945a549ce6dc69203ca05566ac7a22ba` | `3ca9247f7bf672e6cbfb2394b9ac6edac370aaed` |
| ScoreSaber assembly/file | 3.4.2.0 | 3.4.2.0 |
| SS informational SHA | `9b90ec327cb902423d180d6d9a8b6d8ba89d06b7` | тот же SHA, другие DLL SHA256 и MVID |
| PlatformLeaderboardsModel | `DataModels.dll`, `_platform: IPlatformUserModel` | `DataModels.dll`, `_platform: OculusStudios.Platform.Core.IPlatform` |
| PlatformAuthenticationTokenProvider | `PlatformUserModel.dll` | `PlatformUserModel.dll` |
| Штатный Steam user | `PlatformUserModel.dll`: `SteamPlatformUserModel` | `OculusStudios.Platform.Steam.dll`: `PlatformUser` |
| Steamworks managed | `Steamworks.NET.dll`, 20.2.0.0 | `com.rlabrecque.steamworks.net.dll`, 0.0.0.0 |
| Steamworks package / SDK | package 20.2.0; точный SDK локальными metadata не установлен | установленный `Steamworks.NET.txt`: package 2025.161.0, SDK 1.61 |
| Native steam_api64 file version | 08.02.21.95 | 09.31.86.04 |
| Steam interfaces | SteamUser023, SteamFriends017 | SteamUser023, SteamFriends017 |

Все игровые assembly versions в приведённом перечне платформенных сборок равны 0.0.0.0; для идентификации нужны SHA256/MVID. Нативная file version не является номером SDK. Для 1.44.1 номер SDK взят из сопутствующего файла поставки, а не выведен из нулевой assembly version. [IL; metadata поставки, см. native-steam.txt]

Точные основные сигнатуры:

```csharp
// 1.40.8; PlatformUserModel.dll
PlatformAuthenticationTokenProvider(IPlatformUserModel platformUserModel, UserInfo userInfo)
Task<AuthenticationToken> GetAuthenticationToken()
Task<UserInfo> IPlatformUserModel.GetUserInfo(CancellationToken cancellationToken)
Task<PlatformUserAuthTokenData> IPlatformUserModel.GetUserAuthToken()
Task<IReadOnlyList<string>> IPlatformUserModel.GetUserFriendsUserIds(bool cached)

// 1.44.1; PlatformUserModel.dll
PlatformAuthenticationTokenProvider(OculusStudios.Platform.Core.IPlatform platform, UserInfo userInfo)
Task<AuthenticationToken> GetAuthenticationToken()
// OculusStudios.Platform.Core.dll / OculusStudios.Platform.Steam.dll
Task<string> IPlatformUser.GetAccessTokenAsync()
ulong IPlatformUser.userId { get; }
string IPlatformUser.displayName { get; }

// Обе версии; типы встроены в ScoreSaber.dll
Task<IReadOnlyList<string>> Legato.Platform.Friends.IPlatformFriendsProvider.GetFriendUserIds()
Task<string> Legato.Platform.Authentication.IPlatformAuthenticationProvider.GetAuthToken()
```

Имена параметров в примере поясняют назначение; значимы типы, порядок и возвращаемые типы из IL. API не следует выбирать по совпадению имени сборки или версии мода.

`PlatformInstaller` принадлежит `GameInit.dll`: в 1.40.8 связывает `SteamManager`, `SteamInit`, `SteamPlatformUserModel` через `BindInterfacesAndSelfTo(...).AsSingle()`; в 1.44.1 связывает существующий `IPlatform` через `FromInstance(...).AsSingle()`. Это ресурсы игры; BoardX их не создаёт и не уничтожает. Фактическое расположение installer в runtime scene/container требует игровой проверки; IL подтверждает binding, а не наличие объекта в конкретный момент. [IL-DI]

SS `Plugin` устанавливает `AppInstaller` в `Location.App`, `MainInstaller` в `Location.Menu`; `MainInstaller` устанавливает `PlayersFeatureInstaller`. Последний связывает интерфейсы `GamePlatformAdapter` и `GameSessionService` как singleton в своём контейнере. Поэтому это menu-зависимости SS, а не гарантированно доступный app-wide публичный сервис. BoardX тоже устанавливается в `Location.Menu`. [SRC-SS: Plugin, MainInstaller/PlayersFeatureInstaller IL; SRC-BX: Plugin]

## 3. Steam authentication lifecycle

Valve описывает web authentication через `GetAuthTicketForWebApi(identity)` и callback, с последующей серверной проверкой и отменой handle владельцем. `GetAuthSessionTicket` имеет другой контракт; подменять им web ticket нельзя. Publisher key нужен проверяющему backend и не должен появляться в BoardX. Сам этот API не устанавливает разрешение BL/SS для стороннего мода. [V-USER, V-AUTH; подтверждено документацией источника]

### 1.40.8

`SteamPlatformUserModel.GetUserAuthToken()` проверяет `IPlatformInit.IsInitialized`, создаёт локальный callback/TCS, вызывает `SteamUser.GetAuthTicketForWebApi(null)` и ожидает callback либо 10 секунд. Возвращённый `HAuthTicket` сразу снимается со стека (`pop`), не хранится. Callback затем освобождается; `CancelAuthTicket` на этом пути не вызывается. Кеша token на этом пути нет: каждое новое обращение создаёт ticket. [IL-T]

Это подтверждённый недостаток управления ресурсом исследованной реализации: caller получает строку, но не handle для симметричного освобождения. BoardX не вправе искать и отменять чужие tickets, компенсируя это поведение. Callback не проверяет `m_hAuthTicket`, поэтому параллельные обращения могут принять результат другого запроса. Фактическая гонка в игре не воспроизведена. [IL-T; дефект контракта / потенциальная гонка]

### 1.44.1

`PlatformAuthenticationTokenProvider.GetAuthenticationToken()` вызывает `IPlatform.user.GetAccessTokenAsync()`. В Steam `PlatformUser.GetAccessTokenAsync()` возвращает уже сохранённый `accessToken`, иначе присоединяется к незавершённой внутренней задаче, либо запускает её. Внутренняя задача сначала вызывает `TryInvalidateAuthSession()`, затем получает web ticket с identity `oculus-xplat-backend` и сохраняет handle в `sessionTicket`; timeout — 20 секунд. Сброс очищает token/TCS и отменяет сохранённый handle. `Dispose()` также вызывает сброс. [IL-T]

Владелец — игровой `PlatformUser`, а не создавший `PlatformAuthenticationTokenProvider` потребитель. Новая обёртка provider не означает новый Steam ticket. BoardX не должен вызывать private reset/dispose или отменять игровой handle. Серверная пригодность этой identity для BL/SS должна подтверждаться контрактом операторов. [IL-T / не установлено для независимого клиента]

Конструктор Steam `PlatformUser` регистрирует callback на время жизни объекта. `OnTicketForWebApiReceived` проверяет результат, но не handle; записывает `accessToken` и завершает `getTicketForWebApiTcs`. Поэтому собственный прямой `GetAuthTicketForWebApi` может изменить общий token либо попасть в обработчик с неподходящим TCS. Исправить только callback BoardX недостаточно: игровой callback остаётся подписанным. [IL-T; подтверждено отсутствие проверки, последствия — потенциальный риск]

### Потоки, параллельность и регистрация

BL явно переносит платформенную операцию на `UnityMainThreadTaskScheduler`; `Resources.FindObjectsOfTypeAll` требует Unity-контекста. В будущей реализации получать игровые сервисы/платформенную личность следует на main thread, без блокирующих ожиданий. Valve связывает поток callback с потоком вызова `SteamAPI_RunCallbacks`; BoardX не должен запускать собственный callback pump, `Init` или `Shutdown`. Это консервативная политика интеграции, а не утверждение, что весь Steamworks API запрещён вне main thread. [SRC-BLM, V-CORE; рекомендация]

API адресует отмену конкретному handle; документального основания объявлять автоматическую отмену всех старых tickets при каждом новом вызове не найдено. Но независимость всех одновременно существующих tickets и отсутствие серверного вытеснения для пары BL/SS не доказаны. Разделять: несколько native handles, кешированное платформенное доказательство и несколько серверных сессий. Точное допустимое число, повторная проверка одного ticket разными сервисами и момент безопасной отмены остаются вопросами. [V-USER / не установлено]

Отдельной регистрации модуля для вызова уже инициализированного игрового Steam API в исследованном IL нет. Это не доказывает права использовать AppID игры для любого стороннего backend. Своего backend и Valve key в проекте не предполагается; требуется подтверждение принимающих сервисов. [IL / не установлено]

## 4. BeatLeader authentication

Штатный клиент отправляет POST `/signin`, form `provider=steamTicket`, `ticket`, `returnUrl=/`. Серверный `SteamTicketAuthenticationHandler` извлекает ticket из query/form, проверяет его через Steam `AuthenticateUserTicket` с AppID 620980 и создаёт cookie principal по возвращённому Steam ID. `Startup.OnSigningIn` добавляет claim времени выдачи. `CurrentUserID(context)` требует этот claim; принимает Steam ID, а для иных диапазонов учитывает account links. [SRC-BLM: AuthRequest; SRC-BLS: AuthenticationController, OpenIdAuthenticationHandler, Startup, HttpContextExtensions]

В просмотренном обработчике нет build identity проверки BL. Собственный `CookieContainer` и собственный HTTP handler технически позволяют BoardX не зависеть от BeatLeader.dll. Но зарегистрированный endpoint и открытый код не доказывают опубликованную политику разрешения BoardX; auth POST в исследовании не выполнялся. [подтверждено исходниками / не установлено]

Cookie lifetime в `Startup`: 30 дней, `MaxAge`, sliding expiration. POST `/cookieRefresh` требует действительную cookie и переиздаёт её на 30 дней; истёкшую сессию этим способом восстановить нельзя. В исследованном пути нет общего per-user session slot или удаления предыдущей cookie при новом входе. Параллельные cookie-сессии поддерживаются моделью кода, но production deployment, ключи шифрования, изменения private submodule и политика оператора не проверены. [SRC-BLS; подтверждено исходниками, не игровым экспериментом]

**Серверный logout не использовать как локальное отключение BoardX.** `/signout` перебирает OAuth applications и отзывает действующие authorizations пользователя, затем завершает cookie/OpenIddict sign-out. Это имеет более широкий эффект, чем уничтожение собственного контейнера cookies. Из кода не следует глобальная отмена всех независимо выданных cookie, но OAuth-отзыв явно глобален для найденных authorizations. [SRC-BLS: AuthenticationController.SignOutCurrentUser]

### Original Client Integration

В обеих DLL публичен `BeatLeader.WebRequests.WebRequestFactory`, включая:

```csharp
IWebRequest<object> Send(Func<HttpRequestMessage> requestMessageFactory,
    WebRequestParams requestParams, CancellationToken token, bool waitForLogin)
IWebRequest<T> Send<T>(Func<HttpRequestMessage> requestMessageFactory,
    IWebRequestResponseParser<T> responseParser, WebRequestParams requestParams,
    CancellationToken token, bool waitForLogin)
```

`CookieContainer` internal; его читать/копировать не нужно и нельзя по условиям задачи. Вызов `Send` использует штатный клиент и ожидает штатный login; это кандидат read-only интеграции, но не выделенный стабильный сторонний SDK. Клиент добавляет собственный BL User-Agent и использует общий транспорт. Если запрет на имитацию client identity распространяется на любой запрос BoardX через этот транспорт, вариант исключается до согласованного BL адаптера с атрибуцией BoardX. Самостоятельно выдавать свои запросы за BL нельзя. [IL/SRC-BLM: WebRequestFactory; рекомендация]

`BeatLeader.API.LeaderboardRequest.Send(string hash)` в 1.44.1 и `BeatLeader.APIV2.LeaderboardRequest.Send(string hash)` в 1.40.8 публичны, но это singleton hash-list запрос, а не независимый запрос точного metadata tuple BoardX. В 1.40.8 также есть старый internal `BeatLeader.API.Methods.LeaderboardsRequest` с coroutine API. Использование общего singleton способно затрагивать request lifecycle/наблюдателей; автоматически выбирать его резервным API нельзя. Для `WebRequestFactory` ещё надо проверить отмену ожидания login, возврат результата и redirects. Credentials и контейнер штатного клиента в исследовании не читались. [IL-BL / не установлено]

## 5. ScoreSaber authentication

Соответствующий установленному SS commit найден по `AssemblyInformationalVersion`. `CreatePlatformPlayerInfo()` получает platform token, user info и список друзей; для Steam использует auth type 0. `AuthenticateGame` создаёт тело `/api/v2/game/auth`, передаёт `at`, `playerId`, `nonce`, `friends`, `name`. При успехе хранит `sessionId` и key. `GameSession.IsAuthenticated` зависит от непустых этих двух полей, отдельно от Upload Trust. [SRC-SS; IL установленной DLL]

`UploadTrustClient.ApplyAuthMetadata` сразу возвращается для неофициальной и не-development сборки. Это подтверждает наличие обычного пути формирования Game Authentication без Upload Trust metadata в клиентском коде. Это не подтверждает допуск такого клиента production-сервером. Не требуется и не предлагается воспроизводить official/development identity. [SRC-SS]

В текущей публичной схеме Game Auth обязательны `at`, `playerId`, `nonce`; `friends` — строка с default empty. Ответ требует key и sessionId. Нет документированного expiry поля. Это форма сообщения, не гарантия разрешённости, session retention или отсутствия side effects. [API-S]

Не установлены: регистрация read-only клиента, время жизни, отзыв и восстановление, лимит параллельных сессий, вытеснение старой сессии, привязка friends к аккаунту или сессии, merge/replace списка и реакция официального клиента. Повторная авторизация BoardX потенциально меняет серверные Friends; до ответа SS такой эксперимент запрещён условиями задачи. [не установлено / потенциальный риск]

### OAuth

Актуальная схема содержит OAuth authorize-info/approve, token, userinfo, client registration; PKCE — S256. В разрешённых scopes регистрации перечислены только `identity`, `identity.providers`; userinfo возвращает identity и необязательные linked providers. `client_secret` в token schema необязателен, но из этого нельзя вывести поддержку public native clients и loopback redirect. Для Friends bearer contract или scope в изученной схеме не найден. OAuth нельзя сейчас объявлять заменой игровой сессии. [API-S; подтверждено публичной документацией / не установлено]

Original Client Integration SS: `GameSessionService`, `ScoreSaberApiClient`, `LeaderboardQueryService` в изученных исходниках internal. Чтение ключей через reflection недопустимо. Публикации готовых результатов оригинальной таблицы через согласованный read-only интерфейс можно рассмотреть отдельно, но наличие такого стабильного API не установлено. Вызывать штатный auth/refresh ради BoardX не предлагается. [SRC-SS; рекомендация]

## 6. Источник и семантика ScoreSaber Friends

| Сущность | Что подтверждено | Что не установлено |
|---|---|---|
| 1. Возвращаемый provider список | Получается из локального Steam Friends API | Корректность при несовпадающих flags, offline/init failure, изменении списка во время перечисления |
| 2. Список в Game Auth | Строки `"0"` удаляются, остальные соединяются запятой; отдельного добавления You/дедупликации здесь нет | Канонизация связанных SS идентичностей сервером |
| 3. Серверные Friends | Game Auth принимает поле friends | Замена/объединение, собственная социальная модель, lifetime и область account/session |
| 4. Friends leaderboard | Клиент передаёт `pivot=friends`, session headers, limit 10, Hide NA и realm из query | Полный состав, You, позиции, totals и фильтры production относительно 1–3 |

[1: IL-F; 2: SRC-SS/IL; 3: API-S; 4: SRC-SS. Отсутствующие сведения — не установлено.]

В `CreatePlatformPlayerInfo` нет преобразования Steam ID в иную SS identity: используется `platformUserId`, для друзей — исходные десятичные строки SteamID64. Текущий OAuth userinfo допускает primary public ID и linked providers; это дополнительная причина не экстраполировать клиентскую передачу raw Steam IDs на внутреннюю серверную модель. Наличие собственных социальных связей SS этим также не доказано. [SRC-SS, API-S]

Friends snapshot получают при создании platform player info в sign-in; `RefreshUploadTrustSession` использует уже существующий `LocalPlayerInfo`. Отдельного realtime friends subscription на этом пути нет. Начало нового sign-in получает список заново. Для 1.40.8 адаптер явно запрещает использование кеша friends через аргумент false. [SRC-SS, IL-F]

`LeaderboardQueryService` устанавливает `Limit=10`, копирует `hideNAScoresFromLeaderboard`; `filterAroundCountry=true` подменяет scope на location scope раньше обычного выбора Friends. Country/Region — отдельные ветви. В SS 3.4.2 query имеет nullable RealmId, но рассматриваемый builder явно его не устанавливает; запрос использует серверный default. Текущий main с `RealmSelection` новее установленной DLL. [SRC-SS / SRC-SS-HEAD; подтверждено исходниками]

Следовательно, задача воспроизведения Friends остаётся открытой. Даже доказанная Steam-природа provider не даёт права переименовать обычную Steam-ID-фильтрацию в ScoreSaber Friends.

## 7. Реализация IPlatformFriendsProvider

В обеих установках interface и implementation находятся **в ScoreSaber.dll**, namespace `Legato.Platform`, а не в самостоятельной обязательной Legato.dll. `PlayersFeatureInstaller` связывает `BindInterfacesAndSelfTo<GamePlatformAdapter>().AsSingle()`. [IL-F, IL-DI]

1.40.8: constructor принимает `IPlatformUserModel`; `GetFriendUserIds()` возвращает `GetUserFriendsUserIds(false)`. Steam model проверяет initialized, при false возвращает null, иначе пересобирает список при false cache flag. `MakeFriendsUsersIds()` вызывает `GetFriendCount((EFriendFlags)65535)`, затем `GetFriendByIndex(index,(EFriendFlags)4)`, преобразует `m_SteamID` в string. [IL-F]

1.44.1: constructor принимает `IPlatform`; `GetFriendUserIds()` при key `steam` вызывает собственный `SteamFriendUserIds()`, иначе возвращает пустой массив. Здесь тоже count flags 65535 и index flags 4; список формируется при каждом вызове, без отдельного friends cache. [IL-F]

65535 — `All`, 4 — `Immediate`. Valve требует одинаковые flags для count/index. Несоответствие подтверждено в обоих бинарниках. Лишние индексы могут дать nil, а `CreatePlatformPlayerInfo` удаляет строку `"0"`; считать эту фильтрацию доказательством полного и корректного списка нельзя. `GetFriendCount` может вернуть -1 при offline, тогда `List<string>(count)` тоже требует обработки. Не менять игровые DLL или SS; для исследования сравнить количества/состав в RAM с корректным Steam Immediate/Immediate и оригинальной таблицей. [IL-F, V-FRIENDS; подтверждённое расхождение с API contract, игровые последствия не проверены]

Отдельного HTTP запроса к социальному API SS на provider-пути нет. Отсутствие такого запроса в клиенте не исключает серверные связи. Не следует автоматически исправлять flags в будущей реализации и утверждать совпадение с SS без сравнительного эксперимента.

## 8. Альтернативный SS Friends API

Проверены небольшие публичные запросы без cookies/session headers; два тестовых ID выбраны из общедоступной Global-таблицы и удерживались только в памяти. Это не список друзей пользователя. Raw ответы с player IDs не сохранены. Агрегаты: [public-probe-results.json](steam-authentication/public-probe-results.json), [public-comparison-results.json](steam-authentication/public-comparison-results.json). [API-L]

| Проверка | Результат |
|---|---|
| `/api/leaderboard/by-id/{id}/scores?friends=...` | HTTP 200; 2 результата, total 2, вне переданного набора 0 |
| `/api/v1/leaderboard/by-id/{id}/scores?friends=...` | То же на проверенной выборке |
| Один ID второго места Global | 1 результат с rank 2: rank не перенумерован в 1 |
| Повтор одного ID дважды | 1 результат, total 1 |
| page 2 для двух результатов | 0 результатов, total 2, page 2 |
| Пустой `friends=` | 12 Global результатов, общий total; это не пустая Friends-таблица |
| `friends=invalid` | HTTP 400 |
| v2 `pivot=friends`, limit 10 / 100 без auth | HTTP 401 / 401; проверки допустимости независимой auth это не заменяют |

Legacy metadata имеет `total`, `page`, `itemsPerPage=12`; параметры страницы 10/100 в этом contract не заявлены. Текущая публичная схема ограничивает friends строкой длиной 6000 и шаблоном `^$|^\d{1,20}(,\d{1,20})*$`. Это ограничение формата, не доказательство существования или валидности каждой identity. Максимальные наборы не отправлялись. [API-S, API-L]

Порядок двух проверенных результатов соответствует Global score order; стабильность tie-break, особые модификаторы и полная многопагинная сортировка не проверены. Пустая строка не пригодна для представления пустого Friends. Собственный игрок может быть включён как произвольный переданный ID, но автоматическое включение You сервером оригинального Friends не установлено. [API-L / не установлено]

На другой небольшой публичной выборке 12 строк v1/v2 совпали по score IDs, порядку, rank, modifiedScore и total; default v2 совпал с явным realmId=1. `/api/v2/realms` в момент проверки вернул один `Default`, id 1. Это ограниченная текущая совместимость, не гарантия поведения legacy после появления нового active realm. Legacy route не объявляет realmId или Hide NA. Передавать незаявленный параметр и считать фильтр применённым нельзя. [API-L, API-S]

Legacy результат имеет `leaderboardPlayerInfo` с id/name/profilePicture/country/permissions/badges/role и базовые score поля. В нём нет v2 `data`, `metadata.totalItems`, `player`, `accuracy`, `createdAt`, `mods` в ожидаемой форме. Нынешний `ScoreSaberProvider.Parse` его не примет. Понадобится отдельный явный mapping, включая доказанное вычисление accuracy и политику отсутствующих полей `ScoreProfile`; покрытие всех полей не подтверждено. Смешивать ответы в текущем парсере нельзя. [API-L, SRC-BX]

**Gate для выбора альтернативы не пройден:** неизвестны полный серверный Friends set, You, связанные ID, Hide NA, будущее realm-поведение и точное совпадение с оригиналом. Факт работы arbitrary-ID filter сохранён отдельно от вывода о Friends.

## 9. Подписочные звёзды BL

`LeaderboardController.GetLeaderboardByHash` обслуживает именно `GET /leaderboard/{hash}/{difficulty}/{mode}`. Он получает текущего пользователя и `ProfileSettings.ShowAllRatings`, выбирает из БД `difficulty.stars`, `passRating`, `accRating`, `techRating`, `modifiersRating` и status. Затем при `!showRatings && !status.WithRating()` вызывает `HideRatings()`. [SRC-BLS]

`WithRating`: nominated, qualified, ranked, inevent, OST. Дополнительные статусы вне этого множества — unranked, unrankable, outdated по используемой BoardX шкале — могут сохранить имеющиеся рейтинговые данные при ShowAllRatings. Это не обещает, что для каждой такой карты рейтинг вычислен и заполнен. `CurrentUserController` принудительно сбрасывает ShowAllRatings при `!player.AnySupporter()` в пути изменения настроек. Сам metadata reader читает настройку; немедленная ревокация ранее установленного флага после потери подписки вне этого пути не доказана. [SRC-BLS: ModelExtensions, CurrentUserController, LeaderboardController]

`DifficultyResponse.HideRatings()` присваивает null звёздам, трём рейтингам и modifiersRating. Null означает в том числе скрытые или отсутствующие данные; это не нулевой уровень сложности. Ноль также не доказывает отсутствие прав. `predictedAcc` не очищается этим методом; нельзя считать его заменой скрытых звёзд. [SRC-MODELS]

Собственная авторизованная cookie при уже включённом ShowAllRatings **по исходникам** должна открыть эти поля на том же endpoint. Сравнение anonymous/authenticated с подписанным аккаунтом не выполнялось. Проверен только anonymous ranked sample: HTTP 200, status 3, положительные звёзды и ожидаемые rating поля. Настройки аккаунта не менялись. [SRC-BLS; API-L; игровой эксперимент отсутствует]

`BeatLeaderProvider.ParseMetadata` BoardX проверяет hash/difficulty/mode, принимает положительный конечный numeric stars, null/zero преобразует в отсутствие значения; status читает независимо. JSON shape совместим, но причина отсутствия звёзд теряется и должна храниться отдельно в будущей auth модели. `RestRatingMetadataProvider` сейчас считает ranked только statuses 2/3. Серверный `WithPP` — ranked/qualified/inevent, а `WithRating` шире. Подписочные звёзды не дают оснований менять eligibility PP. [SRC-BX, SRC-BLS]

## 10. Возможность параллельных сессий

| Уровень | Подтверждение | Решение |
|---|---|---|
| Steam 1.40.8 | Каждое обращение выпускает ticket, handle теряется | Не устраивать параллельные запросы за ticket; ресурсная проблема требует согласованного пути |
| Steam 1.44.1 | Кеш + общая выполняющаяся задача + game-owned handle | Не отменять и не сбрасывать shared token; собственный raw ticket пока исключить |
| BL cookies | В просмотренном коде нет вытеснения cookie при новом входе | Технический кандидат; production-параллельность проверить только согласованным сценарием |
| BL OAuth/logout | Logout отзывает authorizations по applications | Отключать BoardX локально, не вызывать `/signout` |
| SS Game Session | Клиент хранит пару id/key; политика сервера неизвестна | До ответа SS не создавать вторую сессию |
| BL/SS друг относительно друга | Разные серверы и разные модели credentials | Раздельные транспорты; это не доказывает независимость общего Steam callback |

[IL-T; SRC-BLS; SRC-SS. Серверная параллельность SS — не установлено.]

## 11. Безопасность и изоляция

Ниже — **рекомендации**, а не реализованная функциональность. Production BoardX сейчас анонимен; общий `new HttpClient()` нельзя просто снабдить cookies/headers. [SRC-BX]

Авторизованный транспорт каждого провайдера должен иметь собственные handler/session state, HTTPS allowlist точного origin и разрешённых read-only маршрутов. Публичный транспорт — отдельно, без credentials. Запретить автоматические redirects auth-запросов: штатный BL login может отвечать перенаправлением на `/`, его обработать как отдельно проверенный шаг после подтверждения cookie/identity, без произвольного follow. Не копировать cookies между доменами по примеру BL `ShareCookiesBetweenServers`.

Ticket передавать только в согласованном form POST, никогда в диагностическом URL. Session headers добавлять к конкретному запросу после проверки origin, не в глобальные DefaultRequestHeaders. CDN, аватары, replay download, BeatSaver и другие сервисы не должны получать auth. HTTP body, exception body и заголовки не логировать; диагностировать кодом состояния, duration, count, причиной отказа.

В памяти хранить credentials, текущего владельца, session generation и отдельную capability/entitlement state. Отмена HTTP не означает logout; потеря запроса не означает потерю сессии. При auth failure очищать приватные данные, запрещать публикацию устаревших задач и не запускать бесконечный login retry. При expiry можно только согласованное ограниченное восстановление в меню. Ни оригинальные cookies/keys, ни build credentials не нужны BoardX.

Исследовательские данные содержат только static code/IL, версии, hashes и агрегаты публичных проверок. UserData, cookies, auth headers и процессная память не исследовались. При metadata-инвентаризации был чрезмерно широко прочитан блок assembly attributes SS, содержащий статический credential сборки; этот блок исключён, локальный dump перегенерирован без metadata attributes. Значение не используется и в сохраняемый отчёт/приложения не включено. Это нарушение границы первоначального metadata-сбора, а не получение действующей пользовательской сессии; повторять такой общий dump нельзя.

## 12. Различия между 1.40.8 и 1.44.1

Изменились assembly ownership и constructor платформенного provider, способ получения user info, cache/ownership ticket и native Steamworks. Поэтому общий слой BoardX должен скрывать только проверенные возможности, а не считать API бинарно одинаковыми. Совпадение SS version и informational SHA не означает одинаковых бинарников: Legato адаптеры скомпилированы под разные платформенные API. [IL, assemblies.txt]

В 1.40.8 штатный provider получает friends через игру и проверяет initialization; в 1.44.1 Legato перечисляет Steam напрямую по key `steam`. Flags mismatch присутствует в обоих. Ticket callback в 1.40.8 краткоживущий, в 1.44.1 подписан конструктором игрового объекта. Этот риск нельзя свести к одному общему semaphore BoardX: semaphore не управляет запросами других потребителей. [IL-F, IL-T]

BL 1.40.8 содержит `BeatLeader.API.Authentication` и `BeatLeader.APIV2.Authentication`; у 1.44.1 исследован современный `BeatLeader.API.Authentication`. Соответствие 1.40.8 публичному master не установлено: informational SHA не разрешился через использованный GitHub endpoint. Для этой DLL первичным доказательством остаётся IL. [IL; не установлено для публичного source mapping]

## 13. Предлагаемая архитектура Authentication System

Минимальные роли: platform identity adapter на каждую игровую версию; отдельный session owner BL/SS; request transport; capability state; приватные кеши. Не создавать собственную Steam инициализацию, универсальный social backend или Upload Trust abstractions. SS adapter оставлять недоступным до прохождения договорных gates, а не заполнять заглушкой в production.

Session owner целесообразно держать в пределах menu lifetime BoardX: переход в gameplay при сохранённом объекте приостанавливает работу, а уничтожение меню/Soft Restart уничтожает credentials. App-wide долговечная сессия — отдельное будущее решение, не условие реализации. Main thread владеет игровыми ссылками; HTTP/parse может выполняться асинхронно. Публикация проверяет account/session/menu generation.

| Событие/режим | Session lifecycle | Request lifecycle |
|---|---|---|
| Enabled Off | Очистить собственные credentials и приватные кеши локально | Отменить очередь/выполняющиеся запросы, закрыть публикацию |
| Soft Restart | Уничтожить menu owner; не вызывать серверный logout | Отмена + generation fence; новые задачи только у нового owner |
| Смена аккаунта | Очистить обе provider sessions и все private capabilities | Инвалидировать старое поколение до чтения новой личности |
| Normal | Auth по реальной потребности и разрешённому contract | Запрос ограничен текущим view/map/filter |
| Shadow, Handoff Off | Не инициировать auth | Не готовить авторизованные данные |
| Shadow, Handoff On | Использовать только уже разрешённую актуальную сессию; новая auth отдельно согласуется | Подготовка только полного совпавшего приватного контекста |
| Context Handoff | Не переносить credentials между провайдерами/владельцами | Reuse только при совпадении account/session/realm/filters/friends generation |
| Меню → gameplay/replay | Приостановить; не обновлять/не создавать auth | Отмена, запрет новых запросов и публикации |
| Возврат в меню | Перепроверить личность и capability freshness | Запустить только востребованный запрос нового поколения |

BoardX уже имеет `LocalPlayerSource`, menu gating, transition start/finish и teardown; расширять эти точки, не дублировать discovery и свой игровой launcher. У 1.44.1 текущий LocalPlayerSource читает Valve userId без общего event механизма смены аккаунта; перед использованием сохранённой сессии нужна повторная проверка владельца. [SRC-BX; архитектура — рекомендация]

### Кеширование

| Данные | Минимальная область ключа | Хранение |
|---|---|---|
| Публичные metadata | provider, map/difficulty/mode, явный realm/context | Существующий публичный кеш, только anonymous ответы |
| Авторизованные metadata/BL звёзды | те же + owner, session generation, entitlement generation | Только RAM, отдельный слой |
| SS Friends страницы | owner, session, realm, map, Hide NA, сортировка, page/limit, friends snapshot generation | Только RAM, короткая freshness policy |
| Персональный результат/You | owner, provider, realm, map, применённые фильтры | Только RAM, независимо от общей страницы |
| Friends snapshot | owner, источник, generation, время получения | Только RAM; список не сериализовать и не журналировать |

`RatingMapKey` сейчас содержит `general` / строку `active-realm`, без owner/entitlement и конкретного realm ID. Эти ключи не подходят для приватных ответов. Не отправлять авторизованный результат в `RatingMetadataCache` с disk path. [SRC-BX]

Смена аккаунта очищает все private buckets; auth loss очищает соответствующий provider и You; entitlement change очищает BL ratings/capability, включая отрицательные результаты; friends change инвалидирует все Friends страницы и You eligibility; realm change инвалидирует SS страницы/metadata/You данного realm context. Если серверный friends version недоступен, freshness неизвестна — нельзя переносить старый snapshot как гарантированно актуальный. Public кеш не должен быть заражён приватными ответами даже после истечения сессии.

## 14. Необходимые игровые эксперименты

**Сначала действия пользователя:** получить ответы BL/SS из §15; подтвердить конкретный разрешённый механизм и игровой сценарий; вручную запустить нужную установку; для BL выбрать аккаунт с уже действующим правом и уже включённым ShowAllRatings; для SS выбрать карты с несколькими Friends страницами, собственным результатом и без него. Передавать список друзей, cookies, tickets, ключи, raw логи или screenshots с приватными ID не нужно. Включение настройки подписки пользователем не является частью этого плана: если она выключена, эксперимент расширенных звёзд пропускается.

Все эксперименты ниже **не выполнены** и запускаются только после согласования. Сначала проверки без новой auth; затем отдельно разрешённые session проверки.

| Эксперимент / вопрос | Действие и данные | Допустимость / последствия | Успех / остановка |
|---|---|---|---|
| F1: platform/DI availability | Пользователь вручную открывает меню обеих версий; тип, assembly, доступность и owner identity сравниваются в RAM | Без получения token и HTTP auth; только read-only discovery | Правильный Steam service и menu lifetime / нет сервиса, другой vendor, gameplay |
| F2: provider Friends contract | В меню получить штатный provider результат и корректный Steam Immediate/Immediate snapshot; сравнить RAM sets и counts | Без новой Game Auth и публикации ID; возможно требует минимального исследовательского модуля | Разницы известны агрегатами / null, offline, изменение списка во время сравнения, недоступность разрешённого provider API |
| F3: оригинальная SS Friends семантика | Пользователь открывает Friends и все необходимые страницы, фиксирует Hide NA и realm; сравнение готовых оригинальных результатов с разрешённым кандидатом в RAM | Только согласованный read-only доступ к результатам, без извлечения keys; endpoint legacy допустим после подтверждения права передать полный список | Полное равенство состава/порядка/rank/total/pages/You / первое необъяснённое расхождение, смена realm или friends snapshot |
| F4: BL дополнительный rating | После разрешения собственного login пользователь открывает выбранные ranked/nominated/qualified/event/OST и unranked/unrankable/outdated карты | Собственная cookie; только metadata GET; настройки не менять; выбрать карты с известными непустыми рейтингами | Подписочные значения видны только при праве, public cache чист / отсутствие права, любой неожиданный redirect, auth/ownership mismatch |
| F5: BL параллельные сессии | Проверить штатные read-only функции BL до, во время и после одной BoardX-сессии; начать с одной согласованной попытки | Возможное влияние ticket lifecycle; предварительно решить callback risk, не выпускать raw ticket вслепую; не вызывать logout | Оба клиента работают и личность совпадает / сбой штатного BL, общий token reset, unexpected auth change |
| F6: SS отдельная Game Session | Только после письменного contract; снять агрегатный эталон Friends и штатного session health, создать одну разрешённую read-only сессию с согласованным friends snapshot | Может заменить серверный friends set/старую session; допустимо только если SS заранее объяснил scope и recovery | Оба клиента сохраняют read-only работу и Friends / любое изменение штатного состава, login status или серверный отказ |
| F7: v2 Friends детали | В разрешённой сессии limit 10/100, page boundaries, includePlayerScore on/off, пустая выборка и карта без You; те же realm/Hide NA | Только GET, без upload; сравнить до/после оригинальную таблицу | Равенство полного набора и отдельного You, установлена семантика rank / 401, 403, 429 или отличие состава |
| F8: lifecycle | Пользователь переключает Enabled/Normal/Shadow/Handoff, делает Soft Restart и вручную запускает обычную игру/replay штатным способом | Авторизация только в меню; ничего не отправлять BoardX; смену аккаунта проверять отдельным согласованным запуском | Нет новых auth/HTTP в gameplay, нет поздней публикации/утечки owner, оригинальные моды штатно работают / нарушение любой границы |

Для F3 нужен эталон оригинального SS, а не только две реализации BoardX. При >10 результатах пройти все страницы до совпадающих totals; при 100 проверить совпадение объединения десятистраничных результатов. При небольшом реальном списке нельзя заявлять проверенными многопагинные случаи. Включение You проверять отдельно как элемент выборки и как отдельный playerScore. Глобальный rank legacy не приравнивать к позиции Friends v2.

Наблюдение штатной отправки обычного пользовательского прохождения допустимо лишь как внешний признак нормальной работы оригинального мода; BoardX не отправляет результатов и не подписывается на submission events в этой задаче. Специально отправлять тестовый результат средствами BoardX нельзя.

Если потребуется модуль, его назначение ограничить F1/F2 и обезличенным сравнением F3: типы сервисов, counts, set/order equality в RAM, HTTP status/duration и field presence. Одна menu-команда, явная остановка, отсутствие диска для IDs/credentials, отсутствие auth до отдельного разрешения, отсутствие запуска игры, score/replay/upload кода и патчей платформенных callbacks. Состав auth-части описать и согласовать отдельно; модуль сейчас не разрабатывался.

## 15. Открытые вопросы к разработчикам BL/SS

**BL:** разрешён ли отдельный Steam read-only клиент BoardX через `/signin` с AppID игры? Какую identity ticket ожидает backend для обеих версий и допустимо ли повторное использование game-owned доказательства? Какой поддерживаемый способ получения без ресурсоутечки 1.40.8 и callback interference 1.44.1? Подтверждаются ли parallel cookies, 30-day sliding/refresh, отсутствие cookie-wide revoke и глобальные эффекты logout? Как своевременно определять потерю supporter права без изменения настроек? Разрешён ли read-only адаптер поверх оригинального клиента с явной атрибуцией BoardX? Есть ли native OAuth PKCE contract без backend и доступом к подписочным metadata?

**SS:** разрешён ли независимый Game Auth без Upload Trust; нужна ли регистрация? Account-wide или session-wide friends snapshot; replace или merge; добавляются ли own player, server social relations, linked/primary IDs? Как определяются rank/total/You в `pivot=friends`, Hide NA и active realm? Может ли повторная auth изменить Friends/сессию оригинального клиента? Какие expiry/refresh/revoke/parallel session guarantees? Является ли v1 friends filter гарантированным эквивалентом v2 при полном наборе и как задаётся realm/Hide NA? Есть ли разрешённый Friends OAuth scope либо публичный read-only интерфейс оригинального клиента? Поддерживаются ли native public clients/loopback redirects с PKCE? Как получить корректный provider snapshot при All/Immediate mismatch?

До ответов не подбирать clientKind/build identity, не передавать development credentials, не экспериментировать с upload endpoints и не проверять отказ auth заведомо поддельными tickets.

## 16. Источники с закреплёнными commit SHA

Обозначения подтверждения: **SRC** — исходники; **IL** — установленная DLL; **API** — публичный ответ/документация; **гипотеза/рекомендация** — явно предложенное поведение; **не установлено** — доказательств недостаточно. Подтверждений игровым экспериментом в этом исследовании нет.

Контрольные суммы в `steam-authentication/evidence-sha256.txt` относятся к UTF-8 тексту после удаления BOM и нормализации переводов строк в LF; это сохраняет проверяемость при Git autocrlf. SHA256 исследованных DLL в остальных материалах вычислены по бинарным байтам и не изменены.

- **SRC-BX:** [BoardX исходная база](https://github.com/Knoot/BoardX/tree/aa7d8e5a276b012d4d404e4194ee66b03f457c94). Первичный источник — локальное дерево: `src/BoardX/Plugin.cs`, `LocalPlayerSource.cs`, `BoardLeaderboard.cs`, `src/BoardX.Core/BeatLeaderProvider.cs`, `ScoreSaberProvider.cs`, `RestRatingMetadataProvider.cs`, `RatingMetadataCache.cs`, `LeaderboardHttpTransport.cs`. Доступность внешнего remote не требуется для локальных выводов.
- **SRC-BLS:** [BeatLeader server `1474312940511b2810f403649cae80a15684baac`](https://github.com/BeatLeader/beatleader-server/tree/1474312940511b2810f403649cae80a15684baac): `Auth/SteamTicket/OpenIdAuthenticationHandler.cs`, `Controllers/AuthenticationController.cs`, `Controllers/LeaderboardController.cs` (GetLeaderboardByHash), `Controllers/CurrentUserController.cs`, `Extensions/HttpContextExtensions.cs`, `Extensions/ModelExtensions.cs`, `Startup.cs`, `README.md`. Это inspected public snapshot; соответствие deployed production не установлено. У репозитория есть private submodule, его содержимое не исследовано.
- **SRC-MODELS:** [BL server models `cc3a68cc5804a7f8d879b4e2d675752e83a27e1c`](https://github.com/BeatLeader/beatleader-server-models/tree/cc3a68cc5804a7f8d879b4e2d675752e83a27e1c): `ResponseUtils.cs` (DifficultyResponse.HideRatings, CompactLeaderboardResponse), `Models/DifficultyDescription.cs`. SHA взят из gitlink исследованного server commit.
- **SRC-BLM:** [BL client 1.44.1 informational commit `3ca9247f7bf672e6cbfb2394b9ac6edac370aaed`](https://github.com/BeatLeader/beatleader-mod/tree/3ca9247f7bf672e6cbfb2394b9ac6edac370aaed): `Source/2_Core/API/Authentication.cs`, `WebRequestFactory.cs`, `Methods/AuthRequest.cs`. Assembly SHA — связь metadata, не доказательство воспроизводимого build. Для 1.40.8 SHA `fa7ce653945a549ce6dc69203ca05566ac7a22ba` через использованный endpoint не разрешился; контракты проверены IL.
- **SRC-BLM-HEAD:** [дополнительно исследованный BL client snapshot `3beb784a3ab36b7c113d4cb80a8acc8448bdb69c`](https://github.com/BeatLeader/beatleader-mod/tree/3beb784a3ab36b7c113d4cb80a8acc8448bdb69c). Не подменяет installed DLL.
- **SRC-SS:** [SS installed informational commit `9b90ec327cb902423d180d6d9a8b6d8ba89d06b7`](https://github.com/ScoreSaber/pc-mod/tree/9b90ec327cb902423d180d6d9a8b6d8ba89d06b7): `src/Plugin.cs`, `Features/Players/Services/GameSessionService.cs`, `Features/Players/Domain/GameSession.cs`, `Core/Api/ScoreSaberApiClient.cs`, `Core/Api/UploadTrust/UploadTrustClient.cs`, `Features/Leaderboards/Services/LeaderboardQueryService.cs`. Все пути после Plugin — относительно `src/`. Ключевые платформенные вызовы сверены с IL обеих DLL.
- **SRC-SS-HEAD:** [текущий исследованный snapshot `f985c35500f65b8c831dd1927b7ed0997b1a8f1b`](https://github.com/ScoreSaber/pc-mod/tree/f985c35500f65b8c831dd1927b7ed0997b1a8f1b). Содержит RealmSelection и отличается от установленного SS; не принят за его контракт.
- **IL-F/IL-T/IL-DI/IL-BL:** [идентичность DLL](steam-authentication/assemblies.txt), [native Steam](steam-authentication/native-steam.txt), [selected IL](steam-authentication/il-evidence.txt), [видимость и сигнатуры клиентов](steam-authentication/client-signatures.txt). IL-F: Friends методы и bindings; IL-T: token/callback/lifecycle; IL-DI: installers. Для BL public access/signatures основным доказательством также служит DLL, а для современной ветки — SRC-BLM.
- **API-S:** [публичная ScoreSaber API reference](https://scoresaber.com/api/docs/), прочитана 14.12.2026; schema встроена в HTML Scalar. Адрес `/api/docs/json` в этой проверке возвращал HTML, не самостоятельный JSON. Выбранные контракты сохранены в [public-contracts.json](steam-authentication/public-contracts.json). У динамической документации нет установленного commit SHA; snapshot hashes — в [evidence-sha256.txt](steam-authentication/evidence-sha256.txt).
- **API-L:** [публичные probe aggregates](steam-authentication/public-probe-results.json), [сравнение v1/v2 и BL anonymous](steam-authentication/public-comparison-results.json), дата 14.12.2026. Это live samples, не versioned server source.
- **V-USER:** [Valve ISteamUser](https://partner.steamgames.com/doc/api/ISteamUser#GetAuthTicketForWebApi); **V-AUTH:** [User Authentication and Ownership](https://partner.steamgames.com/doc/features/auth); **V-CORE:** [Steam API callbacks](https://partner.steamgames.com/doc/api/steam_api#SteamAPI_RunCallbacks); **V-FRIENDS:** [ISteamFriends](https://partner.steamgames.com/doc/api/ISteamFriends#GetFriendByIndex). Прочитаны 14.12.2026; страницы не закреплены Git SHA. Современные документы не заменяют IL установленной версии.

## 17. Рекомендации по дальнейшей реализации

1. Для BL согласовать contract независимой cookie-сессии и способ получения Steam proof для обеих игр; отдельно разрешить проблемы ownership/callback. Затем выполнить узкий read-only эксперимент subscribed metadata. Не менять PP policy из-за появления звёзд.
2. Для SS до реализации решить серверную семантику Friends и parallel-session contract. Не считать optional Upload Trust metadata разрешением стороннего клиента. OAuth identity не считать Friends API.
3. Сохранить Anonymous Friends Filter как исследованный кандидат; включать его в архитектуру только после полного сравнения с оригиналом и решения realm/Hide NA/You/pagination/ScoreProfile mapping. Пустую строку никогда не использовать как пустую выборку.
4. Проектировать общую инфраструктуру безопасности и отмены, но provider-specific механизмы оставить разными. Не помещать приватные данные в существующий persistent metadata cache.
5. К реализации 0.21.0 переходить после contract gates. Сейчас достаточно данного отчёта, DLL fingerprints, IL и aggregate API evidence; полноценный AuthProbe, launcher, production build/reinstall, повышение версии и функциональный коммит не выполнялись.

Статическая часть и доступные анонимные проверки выполнены. Архитектурное решение о независимой авторизации и точная SS Friends семантика остаются условными до ответов операторов и согласованных игровых экспериментов.
