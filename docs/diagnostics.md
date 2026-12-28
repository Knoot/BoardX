# Mod Settings, Shadow Mode и диагностика BoardX 0.11.0

С 0.19.0 конфигурационные параметры этого раздела применяются штатным OK → Soft Restart. Действия Open Diagnostics Folder и Clear Diagnostics выполняются сразу. Записи `images` отделяют работу Image System от REST рейтингов. [Подсистема и сценарии](image-system.md).

Score Details Analytics использует kind `scoreAnalytics` для сетевой операции, кеша и результата. Подписанные адреса BL, идентификаторы и тела ответов не записываются. [Описание](score-analytics.md).

В 0.17.0 журнал различает операции `playerProfile` и исследовательские `profileLatencyProbe`. Порядок включения исследования, метрики и правила корреляции описаны в [Player Profile](player-profile.md#временное-исследование-profile-res-05).

В 0.17.1 `queuedAt` относится к входу в транспорт, `sentAt` к началу HTTP, `receivedAt` к получению тела успешного ответа или заголовков ошибки, `observedAt` к обработанному snapshot. Связь измерения с HTTP сохраняется по `correlation` и провайдеру. `httpSuppressed` различает cooldown, истечение бюджета ожидания и закрытое окно отправки. События исследования дополняют журнал. Формат JSONL и схема 4 сохраняются.

[Требования](../BoardX_SPEC.md#106-mod-settings-и-shadow-mode-011x) · [Работы и игровая приёмка](backlog.md#mod-settings-и-shadow-mode-011x)

## Настройки и жизненный цикл

В 0.20.1 строки Mod Settings перенесены непосредственно в `scrollable-settings-container`. IL установленных BSML 1.12.5 (Beat Saber 1.40.8) и 1.14.1 (1.44.1) показывает, что тег делегирует создание в `ScrollViewTag`, где уже есть ContentSizeFitter и доступный разметке VerticalLayoutGroup. Прежний вложенный `vertical` с `vertical-fit="Unconstrained"` повторял компоновку содержимого. Отступы и управление высотой строк задаются на штатном контейнере. Секции, значения и применение по OK → Soft Restart сохранены. Проверка прокрутки и читаемости в игре открыта.

В Mod Settings → BoardX доступны Enabled (On) и Diagnostics → Shadow Mode (Off). Настройки использует существующий конфиг BSIPA. По IL установленных DLL 1.40.8 подтверждены BSML 1.12.5 `AddSettingsMenu(name, resource, host)` / `RemoveSettingsMenu(host)` и LeaderboardCore 1.7.0 `Register/Unregister(CustomLeaderboard)`. `Unregister` рассылает изменение списка, а навигация LeaderboardCore переключает активную удалённую таблицу на доступную или штатную. BoardX не меняет поля или конфигурацию LeaderboardCore.

Отключение останавливает сессию и освобождает представления и временные кеши. Подписки на Unity, переходы сцен и источник игрока снимаются. Привязанный к меню read-only Affinity callback SiraUtil остаётся установленным на срок жизни контейнера и возвращается до обработки карты при Enabled Off. Персистентный кеш и настройки сохраняются. Включение заново регистрирует таблицу.

Shadow открывает первую страницу Global той же `LeaderboardSession`. При показе BoardX на той же карте и странице текущая операция используется повторно. При выключении экрана выбора, начале перехода `GameScenesManager.transitionDidStartEvent` или уходе из MainMenu рабочая сессия отменяется. Запуск после возврата требует меню и актуального выбора. Диагностическая запись при переходе приостанавливается. Уже отправленная порция записи может завершиться, а новые порции не стартуют до возврата. Запросы аватаров, флагов и обход карт не запускаются. В 0.11.0 работают только сценарии Global, поэтому измерений Relative нет.

## JSONL, схемы 1 и 2

Путь: `UserData/BoardX/Diagnostics/boardx-YYYYMMDD-HHMMSSfffZ-<версия>-<session>.jsonl`. Сессия соответствует времени жизни меню с момента создания экземпляра BoardX или с момента очистки файлов. Normal и Shadow могут чередоваться в одном файле. Режим указывается в каждой записи. Normal собирает данные работающей таблицы BoardX. Shadow собирает данные только при включённой настройке и выбранной карте под другой таблицей.

| Поле | Значение |
| --- | --- |
| `schema`, `session`, `boardx`, `game` | Версия схемы, ID диагностической сессии, версии BoardX и игры |
| `utc`, `mode`, `provider` | UTC события, Normal/Shadow, провайдер при наличии |
| `kind`, `detail` | Имя и уточнение метрики |
| `ms`, `value`, `count`, `cycle`, `dropped` | Длительность в мс, значение метрики, число наблюдений, ID цикла при наличии, число потерянных записей перед этой строкой |

- `selection` различает новую карту, другую сложность известной карты и повтор точного контекста. Списки посещений ограничены 4096 контекстами и 4096 хешами в памяти.
- `cycle`, `cycleCancelled` и `ready` описывают запуск, завершение, сбой, отмену и время готовности. `mapChanged` отличает отмену из-за изменения контекста карты. `secondaryAndPersonal` включает ожидание личного результата.
- `http` означает запрос, переданный HttpClient. Значение — байты прочитанного тела, длительность — от отправки до завершения, включая чтение. `httpStatus` хранит код ответа или 0 при отсутствии заголовков. `httpCancelled` различает `:queued` и `:sent`. HTTP и разбор наследуют ID инициировавшего цикла. Для метаданных, которые пережили смену страницы, это ID исходного цикла. `deserialize` измеряет разбор ответов.
- `cache` и `cacheSize` учитывают кеш первичных страниц, метаданных, Top 100, вторичных и личных результатов. `lookup` показывает попадание игрока в Top 100 и результат Personal fallback. `rankExcluded` содержит число кандидатов на обогащение, исключённых по актуальному отрицательному статусу. Оно не равно точному числу сэкономленных HTTP-запросов, поскольку часть кандидатов могла бы найтись в кеше или общей странице.
- GC allocations не измеряются. Разбор и загрузка выполняются на разных потоках и через async-продолжения, а общие счётчики Unity включают работу других модов.

Буфер ограничен 512 записями. Сброс запускается на границе цикла или при накоплении 48 записей, без таймера. Пакеты записываются в фоне и сбрасываются на диск. В 0.11.0 схема 1 прекращала запись после заполнения файла. В 0.11.1 схема 2 продолжает запись в частях с суффиксом -partNNNNNNNN перед расширением. Части сохраняют ID сессии и циклов. С версии 0.12.17 штатная ротация хранит до 32 файлов по 4 МиБ, включая части. При превышении числа файлов удаляются самые старые. 128 МиБ — первоначальный предел для сбора статистики производительности, эффективности кеширования и TTL на нескольких стримах. Достаточность предела оценивается по реальному использованию. Поле dropped учитывает переполнение буфера и записи, сохранение которых не удалось подтвердить. При восстановлении записи счётчик появляется в следующем событии или в отдельной строке journal/loss при сбросе без новых событий. Удаление старых частей по сроку хранения не входит в dropped. После аварийного завершения при чтении допустимо отбросить оборванную последнюю строку. В файл не записываются URL, хеши карт, ID игроков, токены и тела ответов. В обычный игровой лог исследовательские записи не дублируются.

## Передача тестировщиком

1. Выберите нужные настройки и выполните сценарий. Для Shadow оставьте активной другую таблицу и меняйте карты обычным способом.
2. Откройте Mod Settings → BoardX → Diagnostics → Open Diagnostics Folder. Приложите JSONL нужной сессии вручную. Никакой автоматической отправки нет.
3. Clear Diagnostics открывает подтверждение. Подтверждённая очистка удаляет только файлы `boardx-*.jsonl` в папке Diagnostics. Кеш рейтингов и настройки остаются.

## Around You

Кнопка открывает обычную страницу BL или SS из десяти строк в текущей выборке. Для Global подходит подтверждённый ранг результата. Для Country и Following/Friends нужна фактическая позиция из текущей таблицы или совместимых ранее загруженных данных. Известные строки используются по их порядку выдачи. Кнопка недоступна во время загрузки, при истечении срока подтверждения и когда результат уже на открытой странице. Переход использует обычный кеш страниц. При промахе выполняется штатная загрузка целевой страницы.

В `boardx-*.jsonl` события с `kind: "aroundYou"` сохраняют причину недоступности после загрузки личного результата или потери актуальности позиции. `detail` различает отсутствие личного результата или идентификации (`personalUnavailable`, уточнение в `personalStatus`), неизвестную позицию (`positionUnknown`), истечение срока, смену контекста, расхождение результата и позиции и позицию за пределами выборки. Для анализа доступны провайдер, scope, размер выборки, страница, сложность, характеристика, realm, Hide NA, полнота Friends и доступные сведения о ранге. Действуют штатные правила ротации и обезличивания.

## Следующие этапы

Расширение метрик, блоки 100/10, индекс результатов и параллелизм по провайдерам выполняются в порядке задач DIAG-07 и PERF-07–08. Новые схемы сравниваются с 0.11.0 только по сопоставимым полям и сценариям. Восемь исходных файлов 0.11.0 скопированы в локальную папку .local/diagnostics-baseline/0.11.0 вне игровой ротации. Сырые журналы в Git не включаются. Сбор метрик для оценки отмены метаданных предшествует смене политики отмены и любому решению о debounce.
## Дополнения схемы 3 в 0.11.2

Схема сохраняет формат частей из версии 2. Один `http` соответствует одной передаче запроса HttpClient. В `data` указаны `queueMs`, логический номер и размер сетевого блока `page/pageSize` (с единицы), `outcome`, `status` и причина отмены при наличии. `ms` измеряет выполнение после отправки, `value` содержит прочитанные байты. Отдельный `httpStatus` из схем 1–2 удалён. Для расчёта числа отправок учитывайте только `http`. `httpCancelled` различает queued и sent; sent дополняет соответствующий `http`. Причины включают смену карты, страницы, primary, колонок, Refresh, скрытие, уход из меню и отключение. Неатрибутированные отмены отмечены `callerOrBudget`.

В `deserialize.data.records` хранится число разобранных записей результата при доступности. `cycle/started.data` содержит Scope, битовую маску PP/AP (BL 1, SS 2, AS 4), номер и размер визуальной страницы, номинальные сетевые размеры и стратегию. События `enrichment` отдельно считают кандидатов и пропуски из-за колонок. `metadata:persistentHit` отличает свежие записи, прочитанные с диска. Метрики новых общих блоков и индекса будут добавлены с их реализацией.

## Сравнение сессий

Из корня проекта запустите `pwsh -File tools/Measure-BoardXDiagnostics.ps1 -Path <файл-или-папка>`. Скрипт читает схемы 1–5, связывает события с контекстом цикла и печатает JSON с нормализованными показателями, медианой и p95. Профили разнесены по игре, версии мода, схеме, сессии, режиму, первичному рейтингу, Scope, колонкам и участку пагинации. Для схем 1–2 отсутствующие измерения и контекст остаются пустыми. Для схемы 5 дополнительно представлены распределения использования завершившихся блоков и последний накопительный Session Summary каждой сессии. Сравнивайте только совместимые прогоны. Отдельные события выбора карт без ID цикла группируются на уровне сессии и режима. При сбое чтения только последняя оборванная строка может быть пропущена, её потеря отражается в `ignoredTruncatedLastLines`.

## Роли HTTP в 0.11.4

Схема 3 сохраняет прежнюю структуру. В 0.11.4 поле detail для HTTP разделяет primaryBlock, metadata, primaryPersonal, secondaryTop100, secondaryPercentileRelative100, aroundPlayer100 и personalFallback. В 0.11.3 top100 мог означать и первичный сетевой блок. Старые строки не переклассифицируются. Появились negative:hit/miss, personal:pageReuse, personal:deduplicated, personal:sharedBlock, исходы secondaryResult и отсутствие totals для Percentile Relative. Задержка fallback выключена, поэтому метрика её отмены появится только при включении эксперимента. Локальные исходные файлы baseline лежат раздельно в .local/diagnostics-baseline/0.11.0 и .local/diagnostics-baseline/0.11.3.

## Навигация и Handoff в 0.12.11

В JSONL добавлена категория handoff с attempted, completed, partiallyReused и rejected. Записи включают исходного и целевого провайдера, Scope, страницу, совместимость, возраст готовой страницы, reuse готовой или выполняющейся загрузки, You и вторичных данных, elapsed primaryMs и newHttp. newHttp учитывает только операции Normal, отправленные после начала перехода. Уже начатые в Shadow HTTP сохраняют исходный режим. Поле originalPublished отделяет точную публикацию BL от наблюдения запроса. originalRepeatedRequest показывает повтор контекста с неизвестной причиной. URI, токены и ID в записи не входят.

Формат прежних событий и версия схемы не изменены. Measure-BoardXDiagnostics.ps1 группирует handoff по версии, провайдеру и исходу, включая распределения новых HTTP и времени первичной готовности.

## Настройка Context Handoff в 0.12.16

Событие settings/contextHandoff записывает configured и effective при применении настроек и входе в меню, когда идёт сбор. События наблюдения Shadow содержат эффективное значение contextHandoff. При выключенной передаче попытки Handoff не записываются. Если настройка выключена после начала передачи, отклонение имеет причину handoffDisabled. Происхождение уже отправленных HTTP и схема JSONL сохранены, дополнительных событий HTTP из-за самого переключателя нет.

## 0.26.2 — Diagnostics Expansion (схема 5)

Формат схемы 4 расширен. Имена прежних событий сохранены. Время UTC записывается в `utc`, длительности в миллисекундах измеряются монотонным Stopwatch. Возраст объектов, восстановленных с диска, отсчитывается от начала наблюдения в текущей сессии. События от старых операций могут приходить после смены игрового контекста.

| Поле | Значение |
| --- | --- |
| `sequence` | Порядковый номер события в сессии, включая пропущенные записи. У служебной строки journal/loss может быть 0. |
| `context` | Номер текущего игрового контекста на момент записи. Меняется при переходах меню и игрового контекста. |
| `operation` | ID операции внутри сессии, 0 при отсутствии. Для дочерних операций отдельный ID. |
| `cycle` | Унаследованный ID цикла загрузки, 0 вне цикла. |
| `scope` | Область инициирующего цикла (Global, Country, Following/Friends в терминах существующей модели). null вне цикла. |
| `data.request`, `data.block`, `data.entry` | Идентификаторы HTTP-запроса, сетевого блока и кешированной записи соответственно. Область уникальности — session. |
| `value`, `count`, `ms` | Значение, число наблюдений и длительность. Единицы зависят от события в таблицах ниже. |

Для восстановления порядка используйте session + sequence, для связывания разных циклов с одними данными — session + block или request. Scope в основном поле относится к первичному циклу. Для блока используйте его собственный `data.scope`. Отсутствующий ID, null и отсутствие терминальной записи означают неполное наблюдение. Строки с потерями и ротацию учитывайте при интерпретации.

### Lifecycle и HTTP

| kind/detail | Поля и интерпретация |
| --- | --- |
| context/menuEntered, menuExited, outsideMenu, servicesSuspended, servicesResumed | События границ меню и доступности сервисов, включая первый вход. |
| context/mapSceneEntered, mapSceneExited, mapStarted, mapFinished, mapInterrupted | GameCore и подтверждённый StandardLevel setup, результат завершения в data.result. Прерывание фиксируется при уходе из сцены без callback завершения. |
| cycle/queued, started, completed, failed, cancelled | Постановка, старт, успех, сбой, фактическое завершение после запроса отмены. failed содержит stage, category, reason (тип исключения), последний доступный request и lastHttpOutcome. |
| cycleCancelled/<reason> | Запрос отмены, ms с начала цикла. Сопоставить с cycle/cancelled по operation и cycle. |
| operation/started, cancellationRequested, completed, cancelled, failed | Загрузка рейтинговых метаданных и You, data.type, data.reason, ms времени наблюдения. completed означает завершение Task, data.result содержит статус результата (если доступен); unavailable обозначает отсутствующие метаданные. |
| httpLifecycle/queued, dequeued, started, finished, cancelledBeforeSend, suppressed | data.request, kind, waiting, active. Счётчики относятся к запросам основного LeaderboardHttpTransport, учитывают оба типа его шлюзов. |
| httpLifecycle/cancellationRequested | Срабатывание пользовательского/внешнего CancellationToken, data.reason. |
| httpCancelled/<purpose>:queued или :sent | Фактическое завершение отменённого ожидания/запроса, queueMs и reason. Отправленная отмена также имеет финальный http. |
| httpSuppressed/<purpose> | queueBudget, dispatchGuard или providerCooldown. Запрос не отправлен. |
| http/<purpose> | Одна отправка основным транспортом. ms — от отправки до завершения. value — прочитанные байты тела, возможно частичного. data.request, queuedAt, sentAt, headersAt, receivedAt (UTC), queueMs, page, pageSize, status, retryAfterMs, reason, outcome. HTTP outcome: success, cancelled, budgetExceeded, timeout, networkError, httpError, responseRejected, processingError. |
| deserialize/<purpose> | ms времени разбора, data.request (при наличии точной связи с полученным объектом строки), records, page/pageSize, outcome: success, deserializeError, processingError. |
| auth/retry и http/authSignIn, authIdentity, authRatings, authNativeRatings | Повтор существующей попытки авторизации, отдельные HTTP с status, outcome, contentLength (если доступен). bodyBytesKnown=false у авторизованного транспорта. Данные аутентификации не записываются. |

В 0.27.1 `ssCombinedScores` публикует lifecycle `started/finished` для фактической отправки и `http` с результатом, page/limit, временами и объёмом при доступном измерении. `block/created.data.request` совпадает с `http.data.request`. `deserializeMs` измеряет разбор ordinary и optional candidate после чтения JSON. Счётчик `NormalRequestsSent` увеличивается один раз на Normal combined, включая ошибку или отмену после отправки. Public fallback учитывается отдельно. У Handoff `newHttp` остаётся разностью общего счётчика в интервале, поэтому конкурентные Normal-операции могут входить в разность. `youCandidate` сохраняет прежние исходы и различает отсутствие `player`, `selection`, группы PP, времени, replay, профиля и истечение realm.

`value` HTTP означает прочитанные байты тела после обработки HTTP-стеком. Это не измерение трафика на проводе. Auth contentLength имеет семантику HTTP-заголовка, поэтому не прибавляется к известным прочитанным байтам. Значение 0 при bodyBytesKnown=false не следует трактовать как пустой ответ. Измерение очереди не включает ожидание внутри сторонней библиотеки. В основном транспорте нет автоматического retry; Retry-After фиксирует существующий cooldown.

В 0.27.0 события SS `auth` содержат этап, поколение, процессные счётчики proof/post/read/recovery и при наличии HTTP status. `http/ssGameAuth` и `http/ssGuardedScores` содержат request, status, elapsed, размер тела и Retry-After. `exchangeAccepted` отмечает принятие обмена, `identityVerified` — первое подтверждение viewer по независимому эталону. Консоль фиксирует этапы вне зависимости от видимости таблицы, JSONL следует обычному режиму записи Schema 5. [Контракт ScoreSaber](ss-authentication.md).

На 1.40.8 `legacyReady` отмечает завершение начальной операции BL и паузы перед допуском SS. `legacyPlatformNotReady` отмечает отсутствие допуска без выдачи SS proof. События содержат те же безопасные счётчики и поколение.

### Блоки, страницы, Enrichment и кеш

| kind/detail | Поля и интерпретация |
| --- | --- |
| block/created | value — получено записей, ms — загрузка блока целиком, data.block, scope, networkPage, requested, first/last (номинальные позиции с 1), visualPages (для страницы 10), request, bodyBytes, httpMs, deserializeMs. |
| block/display, handoffDisplay | data.block, visualPage, visualSize, value — опубликованные строки визуальной страницы Normal. Повторные публикации одной страницы сохраняются. |
| block/youCandidate, enrichmentCandidate | Поиск кандидата, data.block, index — нулевой индекс записи в сетевом блоке. |
| block/youMatch, enrichmentMatch | Подтверждённое потребление записи внутренней подсистемой, data.block/index. |
| block/enrichmentIndex | Построение индекса PP/AP, value — количество пригодных записей. Само построение индекса не увеличивает число совпадений. |
| block/ended | ms — возраст от создания блока, data.uniquePages, displays, reuses, uniqueRecords (объединение визуальных и подтверждённых внутренних записей), internalOnly, reason. |
| cache/block:hit, block:visualReuse | data.block, ageMs, uses — повторное использование блока из кеша. |
| enrichment/started, candidate, requiresMatch, columnDisabled, rankExcluded | count — число строк-кандидатов; data.columns/phase у started; provider — целевой рейтинг для кандидатов. requiresMatch исключает готовые сохранённые ячейки. |
| lookup/sharedBlock:hit, top100:hit/miss, percentileRelative100:hit/miss, negativeCache:hit, personal:required, personal:score/noScore | Существующие источники совпадений, отрицательный кеш, запрос fallback и его результат. Фактические отправки fallback считать по http/personalFallback. |
| secondaryResult/<status> | Итог конкретного сопоставления. |
| enrichment/lookupsCompleted, finished, cancelled, budgetExceeded | Завершение обработки, готовность вторичных колонок или прерывание. Для полного цикла вместе с You используется ready/secondaryAndPersonal. |

Для Page Utilization по одному block делите число уникальных visualPage на созданные visualPages, для Record Utilization — uniqueRecords на количество полученных записей, когда есть block/ended. Если блок успели вытеснить, сохранённая визуальная страница ещё может быть показана: такие события с тем же ID учитывайте по журналу, даже после ended. Для частоты переходов используйте порядок display, для повторного открытия — число публикаций одной и той же страницы. В сценариях Shadow подготовленные страницы не считаются показанными до Normal. Для ScoreSaber Friends используется отдельная сеть страниц по 12 записей, block/created с scope=friends, cache/friendsPage и deserialize/friendsPage. В display дополнительно присутствует indices с фактическими индексами строк каждого сетевого блока. При фильтрации Friends число потенциальных визуальных страниц заранее не определено, visualPages=null. AccSaber Top100 имеет собственный block/created с purpose, visualPages=null, поскольку блок используется для Enrichment.

Существующие cache/cacheEvict/cacheSize дополнены ageMs, uses, entry при наличии наблюдаемого срока жизни. ageMs — время с создания диагностической записи, uses — количество наблюдаемых повторных обращений. uses=0 в cacheEvict позволяет выделить записи без повторного использования. Причины включают capacity, ttl, refresh, contextChange, clear и replaced. В кешах, использующих собственную семантику статусов, сохраняются профильные события profile, scoreAnalytics, prestigeCatalog, prestigeProfile. data и value могут отсутствовать у некоторых категорий. Размеры объектов в управляемой памяти не оцениваются.

### Image System и Replay

| kind/detail | Поля и интерпретация |
| --- | --- |
| images/miss, deduplicated, http, httpFinished, httpAborted, retry, primaryRetry | ID job в operation, category, очередь и активные HTTP, data.extra со статусом, длиной тела, ID HTTP-попытки и причиной повторной загрузки. httpAborted фиксирует прекращение ожидания и освобождение запроса BoardX. |
| images/workerQueued, workerStarted, sourceInspected | Входные байты, буфер, ожидание Worker, исходные width/height, frames, durationMs. |
| images/reserve, fallback, codecMetrics, upload | Маршрут, причина статического fallback, размер кадра/атласа, число подготовленных кадров; codecMetrics: decodeMs, scaleMs, prepareMs, bitmapBytes, atlasBytes и фактические width/height; upload измеряет создание текстуры, копирование и применение. |
| images/cancelRequested, workerFinished, codecFailure, cancelled, completed, failed | Запрос отмены, выход worker (в том числе во время паузы), окончательная очистка операции на основном потоке. |
| images/menu, paused | Состояние шлюза загрузки/обработки и pump анимаций. |
| images/hit, evicted, retired, cleanup | Возраст ресурса, повторные использования, причина вытеснения, объём retired и ms до подтверждённого освобождения. |
| replay/availability | data.owner, available, reason, source (наблюдаемая доступность). |
| replay/started, cancelRequested, cancelled, remoteDownloadStarted/Finished, localLoadStarted, identityCompatible/Rejected, mapCompatible/Incompatible, modifiersIncompatible, mapAndModifiersCompatible, handedOff, handoffFinished, launchConfirmed, finished | operation — ID действия, data.owner (MyReplay/ScoreDetails), save, data.extra. ms длительности операций загрузки и всего действия. value — байты SS, когда получен массив. Подтверждение запуска BL опирается на существующее событие запуска и проверку активного контекста. SS API подтверждает завершение передачи, поэтому launchConfirmed=false. |

Счётчики resident, reserved, retired — существующий учтённый ресурсный бюджет Image System в байтах. codecMetrics.bitmapBytes и atlasBytes отражают выделенные буферы декодера. Пиковый учтённый объём — максимум resident + reserved + retired в зарегистрированных изменениях, отдельно от промежуточных растров и памяти процесса. Размер BL-реплея может отсутствовать, поскольку нижележащая библиотека возвращает разобранный объект.

### Context Handoff и Session Summary

Handoff использует прежние причины и проверки. attempted/completed/partiallyReused/rejected и новые cancelRequested/cancelled связываются по operation. Поля sourceProvider/targetProvider, sourceScope/targetScope, sourcePage/targetPage, paginationCompatible, retainedMs, cacheAgeMs, ready, inFlight, reusedYou/reusedSecondary/reusedImages, newHttp, primaryMs и totalMs отражают доступные наблюдения. data.reuse различает full, partial и independent по фактически доступной готовой/выполняющейся загрузке и наличию подготовленных аватаров.

`sessionSummary/intermediate` создаётся при первом зарегистрированном событии после пяти минут с предыдущего снимка. `sessionSummary/final` создаётся при штатном освобождении меню, после ожидания доступных операций. data.cumulative=true, throughSequence — последний номер события до снимка, counters — накопительные количества по kind/detail/provider/scope плюс httpOutcome, httpBodyBytes, blockRecords, blocksEnded (число уникальных страниц, отображений, повторов, использованных и внутренних записей завершившихся блоков) и cacheUnused (удалённые записи с uses=0), receivedBodyBytes — известные полученные байты основного транспорта, peakImageBytes — пик учтённой памяти, droppedEvents — наблюдаемые потери к моменту снимка. Ключ вида kind/detail/provider/scope использует "-" для отсутствующей размерности. Для count в enrichment и других групповых событиях учитывается число наблюдений. Снимки заменяют более ранние снимки той же сессии, складывать их между собой или с событиями нельзя. Потеря строки не означает завершение операции. После аварии возможна сессия без финального снимка.

Сохранены 512 записей в буфере, порог сброса 48, ротация 32 × 4 МиБ, запись вне главного потока и приостановка фоновых записей во время карты. Нет таймера сбора Summary. Пока BoardX включён и находится вне меню, неожиданные новые операции наблюдаются с диагностическим режимом Normal при рабочем Mode=Off. Это не открывает шлюзы и не разрешает загрузки в игре. Число ключей групп накопления ограничено 2048. Очистка Diagnostics начинает новую сессию и сбрасывает накопители. Уже существующий кеш может иметь идентификатор без события создания в новой сессии, такие наблюдения неполны. Идентификаторы операций создаются только для корреляции, пользовательские идентификаторы, адреса, тела, токены и cookies в новых событиях отсутствуют.

[Примеры JSONL](diagnostics-schema-5.examples.jsonl) · [Ручная приёмка 0.26.2](diagnostics-expansion-0262.md)
