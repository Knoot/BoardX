# Статус реализации — 0.6.0

## Первый срез этапа 3 в 0.9.0

Подсказка заголовка BoardX показывает активность модов с ID BeatLeader, ScoreSaber и AccSaber. Проверка через BSIPA сохраняется на время жизни меню. Отсутствующий и отключённый мод отображаются одним состоянием. ID AccSaber сверен по установленному манифесту 1.1.3. Эта проверка не определяет поколение клиента или совместимость его внутренних API. BoardX использует публичные REST API, а активность BL/SS учитывается в режиме Auto. Просмотр реплеев и чтение кешей оригинальных модов в этот срез не входят.

## Метаданные SS без новых запросов

Проверенная в игре 0.5.0 зафиксирована коммитом `647e412`. Следующий срез ограничен отображением метаданных первичного SS: ranked/unranked/qualified/loved и фактические stars. Извлекаются из уже загружаемого realm metadata, хранятся immutable с provider/map/context/RetrievedAt и переиспользуются тем же кешем. Исходная сортировка/rank/score/accuracy не меняются; PP applicability остаётся только RANKED. Нулевые/некорректные/неприменимые stars скрываются, неизвестный статус не выдаётся за Unranked.

UI дополняет прежнюю внутреннюю строку состояния, в том числе при пустой таблице; приватная подсказка поясняет ScoreSaber active realm и самостоятельную шкалу звёзд. Новых строк/панелей, polling, игровых API и сторонних зависимостей нет. BL/AS map metadata оставлены следующим срезам; общий StatusService ещё не реализован. Новое отображение в игре агентом не проверялось.

Проверки: 113 offline cases, включая ru-RU numeric parsing, optional/неприменимые stars, provider/map isolation, pagination cache/Refresh; один explicit LiveMapMetadata прошёл. Release build с DLL 1.40.8 — 0 warnings/errors, версия embedded manifest и отсутствие references на рейтинговые плагины проверены. BoardX.dll и BoardX.Core.dll 0.6.0 помещены в IPA/Pending, SHA256 копий совпали со сборкой. Игра не перезапускалась, исходная спецификация и документация идентификаторов сохранены.

Пользователь подтвердил игровой просмотр personal secondary 0.5.0: «показывает». Это подтверждает отображение новой функции, но не закрывает всю матрицу платформ/ошибок или профилирование.

## Личные secondary вне страницы

Проверки предыдущей итерации зафиксированы коммитом `62d2888`. В 0.5.0 добавлены actual secondary PP/AP для личного результата вне отображаемой Global page. Используется прежний SecondaryEnricher с отдельным immutable snapshot, кешем 256/2 минуты и exact identity checks. На странице повторные lookups отсутствуют; вне страницы добавляется не более двух. Число строк, границы UI и отрисовка текста 0.4.1 сохранены. Personal secondary имеет собственные статусы/приватные подсказки и `?` для Unknown play match. Ошибки и несовпавший ID не заменяют personal primary или Global результат.

Новые offline проверки охватывают BL/SS primary, reuse на странице, два внестраничных lookup, Refresh, чужой returned ID, NotFound/Unranked/outage, неверный returned query и поздний ответ после Hide. Stress test 500 прогретых переключений теперь включает personal secondary: прогрев 8 контекстов требует 132 secondary calls (120 для Global + 12 для личных результатов с reuse AS), далее новых вызовов нет, кеш остаётся 132. API routes/игровые зависимости не изменялись; непосредственный просмотр новой функции в игре ещё не выполнен.

SS metadata cache защищён от двух конкурентных cold GET для page/personal ветвей повторной проверкой после ожидания gate. Отмена waiter не отменяет owner, поколение ClearCache запрещает старому ответу заполнять новый кеш. Эти сценарии проверены mock HTTP, без публичной сети. Отдельные personal secondary budget/request limits описаны в api-contracts.md.

Проверки 0.5.0: 99 offline cases прошли, Release build с DLL 1.40.8 — 0 warnings/errors. Embedded manifest/version и отсутствие references на оригинальные рейтинговые плагины проверены статически. Итоговые BoardX.dll и BoardX.Core.dll помещены в IPA/Pending, хеши копий совпали со сборкой; игра агентом не перезапускалась. В этой итерации публичные HTTP smoke tests не повторялись: новые endpoints не добавлялись, изменены orchestration/cache/UI snapshot.

Пользователь подтвердил игровой просмотр 0.4.1: «все ок». Исправление видимости текста принято в игре. Это не заменяет отдельную длительную проверку 100–500 переключений, профилирование или матрицу работы без оригинальных рейтинговых модов.

Проверенная 0.4.1 зафиксирована коммитом `04eb718`. Затем добавлена совместная offline проверка primary/personal/secondary: 500 переключений прогретых контекстов без новых обращений к провайдерам, 20 циклов Hide/Drain с поздними ответами и отмена 99 queued HTTP requests с сохранением gate=1. Полный suite — 87 пройденных cases. Production-код и игровая сборка не менялись. Область проверки и оставшиеся игровые измерения: [lifecycle-validation.md](lifecycle-validation.md).

## Исправление отображения текста 0.4.1

Скриншот 0.4.0 подтверждает отображение личного результата, но выявляет исчезновение большинства основных ячеек. Устранён жёсткий размер шрифта в тесных TMP rect: используется ограниченный auto sizing с сохранением Ellipsis, фиксированных границ и числа строк. Диагноз и ограничения проверки описаны в ui-regressions.md. Release build с DLL 1.40.8 без warnings/errors, 84 offline tests прошли. Обе DLL 0.4.1 помещены в IPA/Pending, совпадение SHA256 проверено. Повторная оценка результата в игре пока не выполнена; игра агентом не перезапускалась.

## Итерация 4: ограниченный срез личного результата

Свежий лог 0.3.1 подтверждает повторные события выбора разных карт/difficulty и native table bounds 76×60, без ошибок BoardX. Это подтверждение обработки контекста, а не визуальная приёмка исправлений геометрии/чужих подсказок.

Добавлена личная строка первичного BL/SS результата внутри прежнего viewport высотой не более 46 units: 10 основных строк стали немного компактнее, зарезервирована внутренняя строка высотой 4. Steam ID читается через optional IPlatformUserModel и проверенный UserInfo API 1.40.8, без рейтинговых модов, auth token или сопоставления по имени. На текущей странице exact ID переиспользует исходную запись и secondary без новых запросов; вне страницы выполняется один personal GET. Для SS unranked/unknown сохраняются rank/score/accuracy, PP скрыт. Разные связанные ID не объединяются, ошибки и отсутствие ID не подменяются отсутствием результата.

Personal cache ограничен 32 query/2 минуты; события смены профиля отменяют старое поколение и очищают personal cache. Проверены поздний ответ при Hide и смене профиля, отсутствие присвоения чужого ID/платформы, различение 404/ошибки, reuse страницы, TTL/Refresh/граница кеша и unranked PP suppression. 84 offline test cases прошли; отдельный explicit LivePersonalScore подтвердил фактические personal rank/score/accuracy BL/SS и PP=null на SS unranked четырьмя анонимными GET. Проверка API не использовала локальный аккаунт игры.

Ограничения: фактическая доступность optional platform binding/Steam ID и читаемость новой строки в VR требуют игрового просмотра; другие платформы пока NoIdentity. Внестраничные secondary для личного результата отложены. Linked mappings, дополнительные scope, replay/data integrations, стики и профилирование не входят в эту итерацию. Согласованная архитектура не изменена. Детали идентификаторов сохранены в player-identity.md; бюджеты — в api-contracts.md.

Release build 0.4.0 с DLL игры 1.40.8 — 0 warnings/errors; embedded manifest/version, BSML XML и отсутствие assembly references на оригинальные рейтинговые моды проверены статически. BoardX.dll и BoardX.Core.dll помещены в IPA/Pending, SHA256 копий совпали со сборкой. Игра не перезапускалась, сторонние зависимости/настройки не изменялись.

## Исправления после игрового просмотра 0.3.0

Пользователь подтвердил загрузку AS, но обнаружил выход таблицы/футера за границы, чрезмерные подсказки, пропуск смены карты и PP=0 на unranked SS. Подробные причины, подтверждения и ограничения: [ui-regressions.md](ui-regressions.md).

Сетка заменена на фиксированную и ограниченную штатными native table bounds, с одним внутренним статусом. Shared HMUI tooltip больше не используется: короткие подсказки каждой ячейки находятся в собственном блоке BoardX. Добавлены симметричный OnEnable и read-only menu affinity observer vanilla RefreshContent; LC notifications сохранены и дедуплицируются. SS ranking status проверяется по metadata, unranked PP не показывается ни в primary, ни в secondary. AP остаётся actual, `?` по-прежнему означает Unknown play match.

71 offline test case и три explicit live tests прошли, Release build с DLL 1.40.8 — 0 warnings/errors. Static checks не заменяют повторный игровой тест геометрии, смены карт и чужих tooltip; точная причина глобального размера чужих подсказок в 0.3.0 не доказана. Игра агентом не запускалась.

BoardX.dll и BoardX.Core.dll 0.3.1 помещены в IPA/Pending установки 1.40.8, SHA256 источников и копий совпали. Обновление применяется при следующем запуске; оригинальные DLL и пользовательские настройки не менялись.

## Итерация 3: AccSaber Reloaded и progressive enrichment

Подтверждены production AS host, OpenAPI и анонимный personal score lookup; контракты и закреплённые источники сохранены в api-contracts.md. Также проверены персональные BL/SS endpoints. Публичный arbitrary-player batch в просмотренных контрактах не найден; выбран ограниченный personal lookup видимых игроков, без обхода вторичных таблиц.

Реализованы SecondaryQuery/SecondaryScore/SecondaryCell с отдельным provenance, точным identity match и PlayMatch=Unknown; RestSecondaryProvider для BL/SS/AS и SecondaryEnricher с максимум 20 lookups, общим HTTP gate=1, кешем до 256 entries/TTL 2 минуты и 30-секундным бюджетом. Primary page публикуется до обогащения и остаётся доступна при любой secondary ошибке. Повторные строки одного игрока дедуплицируются; 429/5xx/network outage останавливают дальнейшие запросы только этого provider на текущую загрузку, не скрывая действующий кеш других игроков. Смена контекста/Hide запрещают позднюю публикацию и кеширование.

UI обновляет две secondary колонки отдельным событием; primary score/rank/accuracy не перерисовываются на каждый ответ. Символы и tooltip объясняют actual/unknown play, no score, error, unsupported и identity mismatch. Для размещения семи колонок уменьшена ширина name/score/accuracy и предел отображаемого имени; новую читаемость требуется проверить в VR. HoverHint metadata сверена с фактической DLL, ссылки кешируются на активации. Новая подписка симметрично снимается в Detach, обычного gameplay Update/polling нет.

Проверки: **60 offline test cases**, Release build с DLL 1.40.8 — 0 warnings/errors. Отдельный explicit LiveSecondaryProviders прошёл: четыре GET (primary + personal BL/SS/AS для одного игрока), без авторизации и игровых модов в процессе тестов. Primary smoke tests ранее прошли в 0.2.0; публичные нагрузочные тесты не выполнялись. XML/resources/отсутствие рейтинговых assembly references проверены статически. Игровой просмотр 0.3.0 и профилирование не выполнялись.

BoardX.dll и BoardX.Core.dll 0.3.0 помещены в IPA/Pending для 1.40.8, SHA256 копий совпадают с Release build. Игра не перезапускалась; оригинальные моды и конфигурация пользователя не изменялись. Повторный показ кешированных secondary cells объединён в один snapshot после начального состояния; тест проверяет число уведомлений.

Ограничения: secondary play всегда Unknown даже при AS blScoreId/ssScoreId — правила обновления ссылок ещё не исследованы; exact ID после канонизации может не совпасть. Отсутствуют personal row, replay/sticks, optional integrations, аватары и остальные пункты полной приёмки. SS Standard-only/active-realm ограничения не изменились. Это очередной срез этапа 2, не завершённый MVP.

Для игрового просмотра: выбрать карту AS (например SHA1 `8f0291484cd2dc2673253cb0f0689166e89fa79d`, ExpertPlus/Standard), проверить AS AP и второй PP, tooltip и неизменность primary. Затем SS/BL, Next/Prev, быстрая смена карты во время enrichment, скрытие/возврат и карта без AS score. Полная матрица оригинальных модов/отправки и измерение frame time/GC остаются отдельными проверками.

## Итерация 2: SS primary и пагинация

Продолжение после игрового просмотра 0.1.0: пользователь сообщил «отображается, результаты загружаются». Это подтверждает регистрацию/показ BoardX, базовый BSML UI и BL-загрузку в его установке 1.40.8. Тест без рейтинговых модов, отправка результатов, длительные переходы и профилирование этим сообщением не подтверждены. Ошибка отдельного SS-патча LC не оказалась блокером просмотра BoardX; сторонние DLL не менялись.

Реализован ограниченный срез этапа 2:

- Независимый SS v2 provider для Standard, фактические score/accuracy/PP, source rank/order, собственные DTO/identity без зависимости от ScoreSaber.dll.
- Auto/BL/SS кнопки на собственном panel, сохранение настройки через BSIPA, Prev/Next и номер страницы. Карта/difficulty/characteristic либо выбор primary сбрасывают страницу на 1; повторное уведомление о том же контексте страницу не сбрасывает. После ошибки есть Refresh и явное переключение, без скрытой замены источника.
- Общий HttpClient/transport для двух providers, один HTTP одновременно; раздельный Retry-After cooldown, bounded body/depth/timeout. BL network lifecycle переиспользуется, не дублируется в SS.
- Immutable LeaderboardQuery вместо MapContext-only cache key: provider/map/context/scope/page/size/player selection. Bounded cache/TTL/debounce/cancellation/generation guard сохранены; проверка полного query в ответе предотвращает публикацию страницы другого источника.
- Панель обновляется событиями, без polling/Update. Новые callback refs и подписка владельца снимаются при menu dispose, transport освобождается после drain собственных операций.
- Обновлены API/identity docs; SS profile ID сохраняется строкой, платформа остаётся unknown. Account matching не превращается в matching прохождения.

Проверки 0.2.0: **41 offline test case**, **2 explicit live tests** (BL и SS page=2), Release build с фактическими DLL 1.40.8 — 0 warnings/errors. XML и embedded resources проверены статически. Live SS использует anonymous REST без cookies/auth и без оригинальных модов в процессе тестов. После установки пользователь подтвердил сценарий **BL → Next → SS → Next → Prev** в игре 1.40.8 сообщением «никаких проблем». Это игровая проверка переключения источников и страниц; сохранение настройки после перезапуска, полная матрица модов и профилирование отдельно не подтверждены.

BoardX.dll и BoardX.Core.dll версии 0.2.0 помещены в IPA/Pending/Plugins и IPA/Pending/Libs соответственно; SHA256 источников и копий совпали. Обновление применится при следующем запуске; агент игру не перезапускал. Сторонние DLL и пользовательская конфигурация не заменялись.

Ограничения: SS только Standard; API scores отвергает явный realmId (400), поэтому используется и маркируется active-realm, его смена сервером внутри TTL отдельно не обнаруживается. Нет AS, secondary enrichment, личной строки, дополнительных scope, replay/data integrations или стиков. Это часть этапа 2, а не завершение этапа целиком.

Оставшиеся игровые проверки: возврат к BL после проверенной последовательности, быстрое переключение, отсутствие данных/ошибки, скрытие/возврат, сохранение manual choice после перезапуска. Далее — отдельная итерация AS/secondary после подтверждения batch API; независимые результаты/provenance и ограничения exact ID остаются обязательными.

## История итерации 1 — этапы 0 и 1

Дата: 2026-12-04. Основная спецификация: [BoardX_SPEC.md](../BoardX_SPEC.md); архитектурные решения не менялись. Цель этой итерации — проверяемая цепочка `LeaderboardCore → menu UI → lifecycle coordinator → BL REST → DTO → UI`, без реализации всего MVP.

## Этап 0

Выполнено: обследование исходного каталога, SDK и локальной 1.40.8; фактические сигнатуры и SHA256 DLL; API/лицензия LeaderboardCore; реальный анонимный BL response; первичное исследование SS/AS и идентификаторов. Постоянные документы: [environment.md](environment.md), [api-contracts.md](api-contracts.md), [player-identity.md](player-identity.md), [licensing.md](licensing.md).

Остаётся: подтверждение рабочего LC UI в игре и совместимого сочетания LC/SS; production-контракты AS, batch enrichment и ряд деталей SS; надёжный локальный player ID без рейтинговых модов. Поэтому этап 0 не объявляется полностью закрытым.

## Этап 1

Реализовано:

- BSIPA single-start initialization, Generated config, menu DI через SiraUtil; один CustomLeaderboard Register/Unregister. Аргументы logger/config передаются конкретному binding, не добавляются как общие logger bindings контейнера.
- Собственные BSML view/panel и переиспользуемые текстовые колонки на 10 строк; rank/name/score/accuracy/actual BL PP, статус загрузки/ошибки/пустой страницы/unsupported, Refresh. Rich text для внешних имён отключён; управляющие символы убираются, длина имени ограничена.
- Core DTO/provenance, map context, exact PlayerIdentityResolver с причиной match; Auto/ручная primary policy. SS выбор сохраняется, но провайдер пока явно unsupported.
- Session coordinator с cancellation, debounce, generation guard, дедупликацией повторного текущего контекста, bounded TTL cache. Статус — immutable LeaderboardState + Changed; отдельный постоянно работающий StatusService пока не нужен.
- Независимый BL HttpClient provider; timeout, max response/depth, single-request gate, локальный Retry-After cooldown; нет автоматического polling/повторов.
- Symmetric отписка и очистка scene-scoped refs, Hide на DidDeactivate/OnDisable, очистка кеша при скрытии; завершение запросов перед Dispose транспорта. CTS принадлежит каждой операции и освобождается в finally. Provider parsing использует один Task.Run на страницу; Unity API остаётся в UI continuation главного потока.

Нет прямых assembly references на BeatLeader/ScoreSaber/AccSaber. Проверены metadata собранного BoardX.dll и отсутствие рейтинговых сборок в Core/mock tests. Из сторонних модов читается только активная metadata BSIPA для Auto; существующие singleton requests, caches, upload/record/replay и регистрации других рейтингов не вызываются/не изменяются.

## Результаты проверок

| Проверка | Результат |
|---|---|
| Debug build с установленными DLL 1.40.8 | Успешно, 0 warnings/errors после штатного NuGet restore |
| Release build с установленными DLL 1.40.8 | Успешно, 0 warnings/errors |
| Автоматические offline tests | 25 тестовых случаев: fixtures, точные string/integer ID, конфликты платформ, отдельные score одного аккаунта, Auto/manual policy, контекст, stale generation, закрытие/возврат, debounce 500 переключений, bounded cache/TTL, ошибки, concurrency/cancellation, Retry-After, response size |
| Реальный запрос через BL provider | Отдельный explicit LiveBeatLeader: 1 тест, успешный GET без авторизации |
| BSML XML / embedded resources | Статическая проверка; после установки 0.1.0 пользователь подтвердил отображение BoardX и загрузку результатов. Полная VR-геометрия не оценивалась |
| Игра без BL/SS/AS и с разными комбинациями | Не выполнялось |
| VR UI, отправка оригинальных модов, menu/gameplay/menu | Не выполнялось |
| Профилирование frame time/GC/RAM | Не выполнялось; измеренных обещаний по производительности нет |

Исходный sandbox блокировал NuGet network: restore с разрешённым сетевым доступом затем прошёл, NuGet audit warnings исчезли. Это не исправлялось отключением аудита. Глобальные настройки/инструменты, установка зависимостей игры и сами оригинальные DLL не менялись. Затем по отдельному поручению пользователя BoardX 0.1.0 установлен через IPA/Pending с проверкой хешей; игру запускал пользователь.

## Обязательная следующая игровая проверка

1. Использовать тестовую 1.40.8 с работоспособным LC. Существующий LC 1.7.0 обращается к отсутствующему типу ScoreSaber 3.4.2, что уже вызывает ошибку в исходном логе; простое наличие DLL недостаточно для совместимости. Подробности в environment.md.
2. Проверить появление одной регистрации, работу без рейтинговых модов, menu DI и BSML parsing, открытие уже выбранной карты, быстрое переключение difficulty/mode, скрытие и возврат.
3. Проверить, что late responses не меняют скрытый/новый UI; в gameplay нет новых HTTP, периодических задач и UI updates. При переходе может кратко завершаться отменённая операция; это отличается от продолжающегося polling. В игре это пока не измерялось.
4. Выполнить offline/mock серию 100–500 переключений с метриками tasks/cache/objects/subscriptions и измерением GC/памяти после прогрева. Текущий тест 500 быстрых переключений проверяет отмену до HTTP и отсутствие pending tasks; он не заменяет Unity resource/profiler test.
5. Проверить совместное существование и отправку результатов BL/SS/AS по контрольному сценарию спецификации. Прямое вмешательство BoardX отсутствует статически, но это не доказательство runtime-совместимости.

## Следующая итерация

Исходный план после итерации 1: игровая приёмка, затем этап 2. Проверка просмотра BL получена от пользователя, SS/cache key/primary/pagination реализованы в 0.2.0 выше. AS/personal row/enrichment остаются в следующих итерациях. Account linking и сопоставление конкретных прохождений — самостоятельный бэклог. Replay/sticks/data integration не реализовывать без проверки целевых API.

Базовый просмотр этапа 1 подтверждён пользователем; его полная игровая матрица остаётся открытой. Нет заявления о завершённом MVP или полной совместимости с 1.40.8.
