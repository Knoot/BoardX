# REST-контракты и исследовательские ограничения

## Окно собственного профиля BeatLeader

Открывается по аватару или нику. При готовой сессии и актуальных данных шапки базовые данные первого экрана требуют трёх запросов JSON при пустом кэше. Для видимых Unranked без звёзд в ответе спустя 600 мс последовательно вызывается тот же механизм проверки доступа и получения рейтингов, что и у основной таблицы. При промахе кэша это до двух запросов на уникальную карту и сложность. Обложки видимых карт сначала берутся из локальных уровней, затем из сервиса изображений. До открытия окна дополнительных запросов нет.

- `/minirankings` получает текущие rank, leaderboardContext, country, countryRank и friends=true через сессию подтверждённого владельца. Место в Country берётся из countryRank, в Global и Friends из rank. При отсутствии сессии публичный запрос с friends=false оставляет доступными Global и Country. Разница PP равна PP соседней строки минус собственные PP из того же ответа. Резервный источник собственных PP — профиль.
- `/player/{id}/history/compact?count=30` возвращает дневные снимки по выбранному контексту. За сегодня сравниваются итоговые PP и место из профиля со снимком 00:00 UTC. При пропусках разница не вычисляется.
- Порог +1 PP относится к новому результату на карте без предыдущего рейтингового результата в выбранном контексте. Для расчёта открытая вкладка BL дополнительно получает `/player/{id}/scores/compact` с `type=ranked`, `sortBy=pp`, `order=desc`, `count=100` и текущим `leaderboardContext`. Обычно хватает первой страницы. Если место вставки ещё неизвестно, запрашиваются следующие страницы, максимум три всего. Кэш учитывает игрока, контекст и общие PP.
- При вставке результата на позицию i с нуля его вес равен `0.965^i`. Все следующие результаты теряют 3,5% взвешенного вклада. Для неполного списка вклад хвоста оценивается по общим PP из профиля за вычетом уже учтённых результатов. Из-за округления возможна небольшая погрешность. При пустой выдаче, несовместимых итогах или ошибке запроса порог скрыт.
- All Scores и Ranked используют `/player/{id}/scores` с count=6 и выбранным контекстом. По умолчанию первыми идут новые результаты. Для Ranked добавляется type=ranked. Компактный ответ в проверенной версии API не содержит названия и автора песни. Attempts использует `/player/{id}/scoresstats`.
- Во всех трёх списках `sortBy` и `order` задают поле и направление сортировки. Доступны дата, PP и точность. В All Scores и Ranked также доступны звёзды и позиция на карте. При проверке Attempts сервер отдавал одинаковую последовательность для `sortBy=stars` при обоих направлениях, поэтому этот пункт в Attempts скрыт.
- `search` ищет по названию, исполнителю или мапперу. В All Scores и Ranked при непустом поиске доступна сортировка Relevance. Она передаёт `noSearchSort=false`, а `sortBy=date` и `order` упорядочивают одинаково релевантные результаты по дате (Newest или Oldest). Очистка запроса в этом режиме возвращает сортировку по дате. Для остальных полей `noSearchSort=true` сохраняет выбранную сортировку. У Attempts параметр `noSearchSort` отсутствует. Границы `stars_from` и `stars_to` применяются на стороне BL к рейтинговым картам. Поля принимают точку и запятую. Пустое поле снимает соответствующую границу. Изменение условий возвращает на первую страницу. Страницы кэшируются с учётом параметров.
- Current и выбор из списка открывают `/map/scorestats?playerId=…&leaderboardId=…`. При отсутствии ID в метаданных текущей карты выполняется один запрос `/leaderboard/{hash}/{difficulty}/{mode}` с проверкой соответствия всех трёх полей. В API обеих выборок попыток нет фильтра контекста. История листается локально по пять попыток и сортируется по дате, PP или точности без изменения исходного массива. При возврате из реплея восстанавливаются условия поиска и обе сортировки. Действует лимит HTTP-ответа 2 МиБ. Для запуска нужны доступная сложность, ссылка на реплей и базовый счёт попытки.
- В списках используются звёзды сложности текущего контекста BL и поля fcAccuracy и fcPp из записи результата. Для полного комбо используются фактические значения. Быстрые переходы объединяются за 120 мс. До успешной загрузки остаётся предыдущая страница. Встроенные песни со статусом 7 могут иметь строковый ID игры вместо SHA1, например FullCharge. У пользовательских карт проверка SHA1 сохраняется.
- У попыток время из `/map/scorestats` отличается от времени начала в [заголовке BSOR](https://github.com/BeatLeader/BS-Open-Replay). На четырёх заголовках расхождение составило от 15 до 220 секунд. Время в истории используется только для отображения и сортировки. Выбранный по URL реплей сверяется по игроку, карте, сложности, режиму и исходному счёту `baseScore` из истории и `ReplayInfo.score` в файле. Поиск локальной записи по времени окончания мог выбрать следующую попытку, поэтому в этом окне используется ссылка конкретной попытки. Правила My Replay и Player details не менялись.
- Если пользовательской карты нет, кнопка попытки по нажатию запрашивает карту по хешу через BeatSaverSharp 3.4.5. Для BeatSaverDownloader 6.0.7 точная версия закрепляется в копии записи, поскольку DownloadSong читает LatestVersion. Подтверждение распаковки — SongDownloaded для этой копии. Затем SongCore 3.15.3 / 3.16.45 обновляет библиотеку через RefreshSongs(false). BoardX оставляет штатное обновление меню без патчей SongCore. Перед обновлением запоминаются выбранная карта и BeatmapKey. В категориях CustomSongs и MusicPacks для восстановления набора используется поле игры _levelPackIdToBeSelectedAfterPresent. После OnLevelPacksRefreshed и события didSelectBeatmapLevelPackEvent вызывается LevelCollectionNavigationController.SelectLevel для исходной карты. Автозапуск ждёт подтверждения выбора строки, появления таблицы и совпадения исходного BeatmapKey (карта, режим, сложность). Отдельно проверяется установленная карта реплея. Ручной выбор другой карты или категории отменяет восстановление. Смена страницы и закрытие окна отменяют автозапуск. Уже установленная карта остаётся в CustomLevels. Встроенные песни через BeatSaver не загружаются.
- Кэш ограничен 16 записями на две минуты. История длиннее 500 попыток удерживается только для текущего просмотра. Смена вкладки отменяет загрузку списка. Закрытие окна отменяет запросы окна. При выходе из меню и смене аккаунта кэш сбрасывается.

Проверка `LiveBeatLeaderProfile` на публичных данных 28.12.2026 прошла для General. На одной сложности из 119 попыток у шести были ссылки. Авторизованный маршрут мини-рейтингов проверяется с тестовой сессией. Клики, графики в VR и запуск старого повтора требуют проверки в игре.

## Вкладка ScoreSaber в окне собственного профиля

Запросы начинаются при выборе SS. Используется `/api/v2` и выбранный в таблице `realmId` (Default или PPv3). Публичные ответы делят с BL кэш из 16 записей на две минуты. При смене провайдера запросы предыдущей вкладки отменяются.

- `/players/{id}/profile` даёт текущие PP, ранг, порог результата для +1 PP (`plusOnePP`) и историю за 30 дней. Изменения за сегодня считаются относительно снимка на 00:00 UTC. Пропуски и оценочные точки остаются пустыми.
- `/players` загружается по позиции игрока в выбранном рейтинге. Country использует `countries` и `countryRank`, Global использует `rank`. Отображается до пяти соседних позиций с разницей PP относительно владельца профиля. Второй рейтинг загружается по нажатию.
- Для Friends используется `pivot=friends` через действующую игровую сессию BoardX. Список Steam сверяется со снимком сессии. В URL нет списка друзей. Ответ ограничен участниками снимка и не попадает в кэш. Отсутствие сессии не блокирует публичные данные.
- Scores объединяет Recent и Top через `/players/{id}/scores?personalBest=true`. Attempts запрашивает `personalBest=all`. Параметры `sort=recent|oldest|top|accuracy`, `search` и `hasReplay=true` применяются на сервере. В каждом списке шесть строк. Звёзды и PP относятся к рейтинговой сложности выбранного реалма.
- Current получает ID через `/leaderboards/hash/{hash}/SoloStandard/{difficulty}`. Выбор песни из списка уже содержит этот ID. История запрашивается с `personalBest=all` и `leaderboardId` по пять попыток. Для реплея используются ID и модификаторы конкретной попытки с `hasReplay=true` после сверки владельца, карты и сложности. Загрузка отсутствующей карты и возврат к списку используют общий механизм окна профиля.

Публичные маршруты проверяет `LiveScoreSaberProfile` в обоих реалмах. Для Friends используются тестовая сессия и синтетические ответы. Отображение в VR, реальная сессия Friends и запуск повтора проверяются в игре.

## Вкладка AccSaber в окне собственного профиля

Открытие AS запускает запросы к `https://api.accsaber.com/v1`. Категория выбирается нажатием на строку Overall, True, Standard или Tech в правом блоке. Для всех четырёх категорий хватает одной выдачи `users/{id}?statistics=true` и одной `users/{id}/skill`. Skill отображается по шкале 0–100. Порог для +1 AP берётся из `categories/{category}/ap-to-next` внутри профиля, только при наличии `rawApForOneGain`.

- Для графиков AP и ранга используется `users/{id}/statistics/historic`. Это снимки изменений с произвольным временем. Для каждой из 30 отметок берётся последнее известное состояние к полуночи UTC из запрошенных 60 дней. До первого снимка график остаётся пустым. Изменение за сегодня считается от начала текущего дня. Country и Global загружаются по выбору через `leaderboards/{category}`, для страны передаётся `country`.
- Scores и Missing поддерживают поиск и выбор категории. В Missing доступны границы сложности `complexityMin` и `complexityMax`. Список содержит сложности без результата, в том числе с уже установленными картами. Кнопка загрузки сверяет карту и сложность через `maps/{mapId}`, затем использует существующую загрузку точной версии по хешу с восстановлением исходного выбора. Само открытие вкладки ничего не устанавливает.
- Attempts показывает доступные попытки из `users/{id}/plays` по всем категориям. Фильтра категории в этом маршруте нет. Для Attempts и Missing сервер не присылает SHA1 в списке. Метаданные запрашиваются только по нажатию. Имя обложки BeatSaver используется как подсказка для локального отображения.
- В Current и истории выбранной сложности Scores показывает версии результата за период до 240 месяцев из `scores/historic`. Attempts показывает попытки с тем же `mapDifficultyId`. Параметры возврата после реплея включают вкладку AS, категорию, вид истории и страницу.
- В Attempts при `hasReplay=true` используется `users/{id}/plays/{endedAt}/replay.bsor` с точным временем окончания. Файл для плеера BeatLeader проверяется по игроку, карте, режиму, сложности, исходному счёту и секунде окончания. В Scores проверяются связанные результаты по `blScoreId`, затем при отсутствии подходящей записи по `ssScoreId`. Подбор по близкому времени не применяется.

Проверка `LiveAccSaberProfile` использует публичные данные без сохранения реплеев и карт. Для одного публичного BSOR отдельно сверены заголовок, игрок, хеш, сложность, режим, счёт и время с записью попытки. Воспроизведение и возврат из игры требуют ручной проверки.

## Выбор контекста BL и реалма SS

28.12.2026 анонимные GET к [BeatLeader](https://api.beatleader.com/mod/leaderboardContexts) и [ScoreSaber](https://scoresaber.com/api/v2/realms) подтвердили 11 контекстов и два реалма. Список закреплён в `RankingModes`. Контекст BL и реалм SS выбираются в двух выпадающих списках слева от кнопки Around You в строке пагинации. Настройки сохраняются независимо. Исходный выбор — General и PPv3. При изменении открывается первая страница с прежним scope. Для обеих таблиц выбор входит в ключ карты, страницы, результатов, метаданных и отсутствующих результатов. После игры сбрасываются результаты этой сложности для всех режимов.

BL использует ключи v3 `general`, `standard`, `fs`, `sf`, `nopause`, `golf`, `scpm`, `ss`, `bfs`, `bsf`, `dnc`. Classic соответствует `standard`. Для профиля и личного результата используется `leaderboardContext` с числовым ID из реестра, для General сохранён прежний запрос. В Faster Song таблица и личный результат с ID контекста 8192 вернули один Score ID и 552,54364 PP. Для нестандартного контекста личный результат проверяется по биту `validContexts`. В Dance и при несовместимых модификаторах вторичные BL PP ожидают серверного ответа.

SS использует выбранный `realmId` для страниц, Friends, личного результата, профиля и метаданных. У [Default](https://scoresaber.com/api/v2/realms/1/pp-curve?leaderboardId=283461) общая кривая из 37 точек. Для предварительной оценки без положительных модификаторов применён приближённый коэффициент 42,1139 на звезду по публичным данным таблицы 283461. На 301388 расхождение одного примера составило около 0,007 PP. Итоговые значения берутся с сервера. Проверки в `RankingModesTests` охватывают в том числе поздний ответ после переключения и изоляцию профилей.

## Предварительные PP/AP

Проверено 28.12.2026 на публичных ответах и числовых примерах в `LocalPointsTests`. До получения вторичного результата BoardX показывает оценку для прохождения из основной строки, включая отдельную строку You. Лучшее прохождение на другом сервисе может отличаться. Оценка не попадает в кэш результатов и не подтверждает личность или совпадение прохождений. При сетевой ошибке остаётся оценка с пояснением в подсказке. Подтверждённое отсутствие результата убирает значение. После ответа число перерисовывается при изменении отображаемых сотых. Маркер совпадения прохождений и подсказка обновляются независимо.

- BL использует [PPv4.2](https://github.com/BeatLeader/beatleader-website/blob/38b04d3c39570c1dcca6a9fca5cafbdf33ca5e49/src/utils/beatleader/rebalanced-pp.js) по реализации [PPPredictor.Core](https://github.com/Knoot/PPPredictor.Core/tree/0f05980). Для профилей скорости нужны predictedAcc, sliderPercentage, notes и noteSpan. Кэш метаданных BL получил ключ `native-hash-v2`. Несогласованные звёзды, отсутствующие параметры и неизвестные модификаторы исключают оценку.
- SS использует [кривую выбранной сложности realm 2](https://scoresaber.com/api/v2/realms/2/pp-curve?leaderboardId=283461) при совпадении maxScore и отключённых положительных модификаторах. Один фоновый GET при активной вторичной колонке SS обслуживает все строки и страницы выбранной сложности до смены карты, скрытия или Refresh. Загрузка результатов идёт параллельно. На полной кривой из 653 точек для 1 006 723 / 1 024 995 получено 546,470710 PP.
- AS использует 57 точек [AccSaber Score Curve](https://api.accsaber.com/v1/curves) и множитель `61 × (complexity + 18)`. Для complexity 10,9 и точности 0,9931802517 получено 1155,497489 AP.

## ScoreSaber PPv3

При выборе PPv3 BoardX передаёт `realmId=2` в v2 hash metadata, Global/Country, Friends, Personal, secondary, combined/guarded и `players/{id}/basic`. У stats по Score ID нет параметра realm. Ключ метаданных `realm-2` исключает прежний `active-realm`. Профиль с несовпадающим realm сохраняет страну без рангов и PP. Для combined и подтверждения identity требуется свежий realm 2.

Анонимные GET 27.12.2026 подтвердили Default (1) и PPv3 (2) в [реестре](https://scoresaber.com/api/v2/realms). На WAKE UP, SoloStandard/9, leaderboard 283461, [метаданные](https://scoresaber.com/api/v2/leaderboards/hash/8a1df046ce6737d7199676990fc19b78e067a3eb/SoloStandard/9?realmId=2) и basic вернули PPv3. Для одного Score ID при modifiedScore 1 006 723 и rank 1 таблица и Personal v2 дали 546,47071 PP. Personal realm 1 и обе проверки v1 Friends с разными realmId дали 509,687 PP. Явный Country US принял limit 12. Старый v1 не подходит для PPv3.

На [нерейтинговой карте 354008](https://scoresaber.com/api/v2/leaderboards/hash/1CC0CCB40969D5BDF1631930CB3119F4F89C3722/SoloStandard/1?realmId=2) сервер вернул Default / UNRANKED. В обоих realm совпали total 937 и первый modifiedScore 169 785, PP 0. Разрешено сохранить этот статус без звёзд, PP и допуска к combined. Прочие несовпадения realm отклоняются. На 1.40.8 с BoardX 0.27.2 журнал подтвердил `identityVerified` и успешные ответы [Friends](handoff-reliability.md).

## BeatLeader Prestige и Experience 0.24.0

Анонимные production GET проверены 17 декабря 2026 года. `/experience/levels` вернул массив из 11 объектов, 2517 байт JSON в одном замере. `id` идентифицирует запись каталога, `level` означает значение Prestige 0–10 и служит ключом. Остальные поля ответа — `smallIcon`, `bigIcon`, `color`, `prestigeAnimationLink`. Ссылки на анимацию присутствовали для 0–3. Оба набора значков, включая Prestige 0, вернули `image/png`, 1024 × 1024, RGBA, напрямую с `cdn.assets.beatleader.com`. С 0.24.1 BoardX выбирает `bigIcon` по уровню и допускает HTTPS PNG на CDN BeatLeader. Уровень без допустимого `bigIcon` исключается из списка значков. Дальнейшая загрузка подчиняется правилам [Image System](image-system.md).

### Сравнение значков Prestige в 0.24.1

В обеих установленных DLL BeatLeader 0.10.666 менеджер Prestige получает URL из `BigIcon`. Сопоставление production PNG одинакового размера показало, что `smallIcon` для уровней 1–10 упрощает сам рисунок. Например, у Prestige 2 `smallIcon` содержит однотонный треугольник, а `bigIcon` содержит грани и несколько оттенков. Оба набора успешно прошли один и тот же декодер с выходом 96 × 96 RGBA. Все `bigIcon` дали по одному кадру с прозрачным углом. Отличия сохранились у Prestige 1–10, результат Prestige 0 совпал пиксельно. [Каталог BeatLeader](https://api.beatleader.com/experience/levels) · [Менеджер значков BeatLeader](https://github.com/BeatLeader/beatleader-mod/blob/3beb784a3ab36b7c113d4cb80a8acc8448bdb69c/Source/2_Core/Managers/DataManager/PrestigeLevelsManager.cs).

| Prestige | `smallIcon`, байт PNG | `bigIcon`, байт PNG | Различающиеся RGBA-пиксели из 9216 |
| --- | ---: | ---: | ---: |
| 0 | 23549 | 23549 | 0 |
| 1 | 6272 | 11456 | 2772 |
| 2 | 16747 | 63356 | 4057 |
| 3 | 6288 | 18130 | 4616 |
| 4 | 18189 | 65187 | 3092 |
| 5 | 17426 | 55772 | 4078 |
| 6 | 9296 | 32360 | 4928 |
| 7 | 35743 | 99710 | 3998 |
| 8 | 13625 | 64953 | 6279 |
| 9 | 39134 | 100983 | 4782 |
| 10 | 163314 | 218449 | 5545 |
| **Итого** | **349583** | **753905** | |

В измеренной выборке тело PNG на холодной загрузке увеличилось на 0–63967 байт в зависимости от Prestige. Количество запросов зависит от востребованных значков и попаданий в кеш. Повторный потребитель того же URL использует общий ресурс.

### Профиль, прогрессия и кеширование

`/player/{id}?stats=false` вернул точный `id`, `platform: "steam"` и целые `prestige`, `level`, `experience`. В просмотренных профилях были Prestige 0, 7 и 10, включая уровни 0 и 100. Три замера декодированного JSON дали 1406–1479 байт. Для тех же трёх игроков `/api/player/{id}/basic` ScoreSaber вернул тот же точный ID. В BL `/v3/scores/{hash}/{difficulty}/{mode}/general/global/page` вложенный `player` содержал Prestige, а `level` и `experience` были нулевыми даже для профилей с ненулевым XP. Проверенный BL personal GET `/score/{id}/{hash}/{difficulty}/{mode}?leaderboardContext=General` вернул полную прогрессию во вложенном `player`. XP профиля читается только из собственного профильного снимка. В Score Details Prestige соответствует данным профиля в полученном ответе, время ответа может отличаться от времени результата.

Experience — накопленный XP внутри текущего уровня. Сервер прибавляет XP, вычитает порог при переходе и обнуляет остаток на уровне 100. Порог равен `Math.Round((500 + 50 * level) * Math.Pow(1.2f, prestige), MidpointRounding.ToEven)`. Сервер вычисляет степень и произведение в double с основанием из литерала float. Установленный BeatLeader 0.10.666 в обеих целевых играх использует `Mathf.Pow` и `Mathf.Round` с промежуточным float. При Prestige/Level 7/12, 9/36 и 10/59 порог установленного клиента на 1 XP больше. BoardX следует порогу перехода сервера. Уровень ограничен 0–100, Prestige 0–10. На 100 шкала заполнена, следующего уровня нет. При Prestige 10 опыт продолжается до уровня 100 по той же формуле. Нули валидны, отсутствующие, null и некорректные значения считаются недоступными. [Серверный расчёт](https://github.com/BeatLeader/beatleader-server/blob/1474312940511b2810f403649cae80a15684baac/Controllers/ReplayController.cs) · [уровни Prestige](https://github.com/BeatLeader/beatleader-server/blob/1474312940511b2810f403649cae80a15684baac/Controllers/ExperienceController.cs) · [код интерфейса BL](https://github.com/BeatLeader/beatleader-mod/blob/3beb784a3ab36b7c113d4cb80a8acc8448bdb69c/Source/8_UI/Leaderboard/Components/TopPanel/ExperienceBar.cs).

Score Details проверяет Prestige в открытом результате BL, затем в собственном подтверждённом снимке BL, затем в доступном вторичном BL результате того же игрока. Для SS требуется канонический SteamID64 пользователя (public universe, individual, desktop instance), точное равенство ID и `platform: "steam"` в BL. Отсутствие платформы в SS допускается, известная конфликтующая платформа исключает сопоставление. Публичный запрос `/player/{id}?stats=false` выполняется по необходимости для открытой модали. Ответ с другим ID отклоняется. Кеш до 128 записей хранит Prestige и платформу 5 минут, отсутствие данных и временные ошибки — 2 минуты. Запросы одного ID объединяются, уход последнего потребителя отменяет запрос. Профиль текущего аккаунта продолжает использовать свой отдельный штатный кеш.

Каталог загружается по требованию, общий для профиля и Score Details. TTL 24 часа, при ошибке остаётся последняя пригодная версия с повторной попыткой по потребности через 2 минуты. Дублированный уровень исключается. При холодном показе профиля с известным Prestige возможны один GET каталога и один GET значка, дополнительного GET профиля для XP нет. При попадании в кеш повторное открытие стоит 0 Prestige GET. Переключение страниц само по себе их не создаёт. Открытая модаль может добавить один GET профиля, один GET каталога и один GET ещё не кешированного значка. При выключенной системе новые Prestige GET отсутствуют, а результаты отменённой работы не применяются. Эти значения описывают маршрутизацию и кеширование. Счётчики на реальном игровом сценарии требуют проверки в Unity. BoardX выполняет только операции чтения.

Research VI подтвердил в Windows Steam отдельную сессию через `POST /signin` с proof штатного игрового provider и User-Agent BoardX. `GET /user/id` подтвердил identity на обеих версиях. На 1.40.8 получено различие анонимных и авторизованных метаданных для одного точного Unranked chart. Результат относится к контролируемому эксперименту. [Research VI](research/bl-steam-authentication-vi.md).

В 0.22.0 эта форма входа используется отдельным клиентом BoardX. Публичные профили, таблицы и Following по-прежнему обслуживает анонимный клиент. Приватные GET ограничены проверкой identity и метаданными карты. [Контракт и жизненный цикл авторизации](bl-authentication.md)

Research V подтвердил по IL, что на каждой целевой версии Steam BL и SS используют один игровой вход для получения proof. На 1.44.1 игровой объект поддерживает общую незавершённую операцию. Допуск третьего caller и отдельной BL read-only сессии остаётся открытым. [Research V](research/bl-steam-authentication-v.md).

Research IV подтвердил публичные компоненты Tech/Acc/Pass для контрольной Ranked карты и профиля. Независимый Steam login и подписочные данные остаются заблокированы условиями безопасного выпуска ticket и проверки собственной сессии. [Доказательная база](research/bl-steam-authentication-iv.md).

Контракты BL и SS для статистики конкретного скора, преобразование сетки и шкал описаны в [Score Details Analytics](score-analytics.md).

Для Player Profile 0.17.0 см. [профильные endpoints и проверку живых ответов](player-profile.md#rest-контракты).

Дата: **2026-12-04**. Здесь разделены реально полученный ответ, статическое чтение текущих контрактов и непроверенные возможности. Серверные API меняются независимо от Beat Saber 1.40.8. Версия PC-клиента/main не считается версией игрового API. Массовые запросы и нагрузочные тесты против сервисов не проводились.

## ScoreSaber Friends

BoardX использует [v2 Friends](scoresaber-friends.md#контракты-и-кеш) с игровой сессией. [Исследование legacy](research/ss-friends-legacy-compatibility.md) относится к прежнему маршруту v1.

## BeatLeader — реализованный provider (0.2.0)

Источники: [Swagger UI](https://api.beatleader.com/swagger/index.html), [полная OpenAPI-схема](https://api.beatleader.com/swagger/blapifull/swagger.json), [ScoreController commit 1474312](https://github.com/BeatLeader/beatleader-server/blob/1474312940511b2810f403649cae80a15684baac/Controllers/ScoreController.cs). Адрес `/swagger/v1/swagger.json` вернул 404; действующий адрес найден в официальном `swagger/index.js`, не угадан.

```text
GET https://api.beatleader.com/v3/scores/{hash}/{diff}/{mode}/general/global/page?player=&page={page}&count=10
```

Реальный ответ 200 без cookies, bearer token и оригинальных модов проверен как ручным запросом, так и реализованным HttpClient provider. Smoke-map: `9102a2152ed870745006858ea037818f6a1eae81`, `ExpertPlus`, `Standard`. Это воспроизводимый пример карты, не fixture с персональными данными. Результаты/rank могут измениться.

| Поле/параметр | Подтверждённая семантика и использование |
|---|---|
| hash | Custom map SHA1 в lowercase; UI принимает только `custom_level_` + ровно 40 hex. WIP suffix не отрезается. OST и не-SHA1 identifiers не поддерживаются срезом |
| diff | Easy/Normal/Hard/Expert/ExpertPlus из BeatmapDifficulty |
| mode | `BeatmapCharacteristicSO.serializedName`, URI-escaped без подмены Lawless на Standard; поддержка каждого режима сервером отдельно в игре не проверена |
| context/scope/method | Фиксированы `general/global/page`; general — обычный General context. `standard` на сервере означает NoMods, его нельзя считать синонимом general |
| player | Пустой ID допустим для Global page без персональной selection, подтверждено реальным запросом |
| page/count | 1-based page; count=10. metadata.page/itemsPerPage валидируются. В 0.2.0 реализован Prev/Next; реальная page=2 вернула rank 11 первым |
| metadata.total | Число результатов, int; не используется для изобретения rank или локальной пересортировки |
| data | Массив до 10 score; порядок сохраняется из API |
| data[].id | Score ID, string/integer → точная строка |
| playerId, player.id | Profile ID, string/integer → точная строка; согласованность двух значений проверяется |
| player.platform | Необязательная строка платформы; не выводится из числового ID |
| rank, modifiedScore | Исходные rank и modified score; не переиндексируются и не пересчитываются |
| accuracy | Доля 0–1; UI умножает на 100 только при форматировании процентов |
| withPp, pp | При withPp=true отображается фактический pp; иначе nullable unknown, не автоматически 0 |
| timeset, modifiers | Сохраняются как исходные значения; ties/соответствие прохождения по ним не определяются |
| selection | С 0.27.1 пригодный результат владельца может обслужить You. Проверяются точный ID, привязка к leaderboard и фильтру, поля счёта и действий. Prestige обязателен, Level и Experience допустимы частично или неизвестными. [Контракт и ограничения](you-row-optimization-0271.md#beatleader) |

Реальная страница имела metadata `{itemsPerPage:10,page:1,total:283}` в момент проверки. Это не фиксированное ожидаемое значение теста. В репозитории хранятся только небольшие синтетические обезличенные fixtures наблюдённой формы, не скопированные профили/аватары/replays.

Сервер GetByHash3 для неизвестной карты/режима может вернуть 200 с пустым data/total=0; UI сообщает «No scores returned for this map/context», не утверждает наличие/отсутствие аккаунта или однозначный ranked status.

### Ошибки и ограничения ресурсов

| Ситуация | Реализация |
|---|---|
| 404 | Ошибка текущего запроса, не пустая страница и не нулевой PP; без автоматического повтора |
| 429 | Retry-After delta/date; при отсутствии заголовка локальный cooldown 30 секунд. Ранний ручной retry блокируется локально. Повтора по таймеру нет |
| 5xx, прочий non-2xx | Ошибка; пользователь может явно повторить Refresh |
| timeout | 15 секунд после получения сетевого слота; отмена распространяется на чтение тела |
| malformed/несогласованные данные | Ошибка контракта, не кешируются как корректный/пустой результат |
| response size/depth | До 2 MiB, JSON depth до 64, до 10 строк; идентификаторы float отклоняются |

Это защитные **локальные** бюджеты BoardX, а не объявленные лимиты BL. Численные публичные rate limits не подтверждены. 404/429/5xx проверялись mock transport, не искусственным провоцированием ошибок на сервере. Данные ошибки не отключают provider на всю сессию.

Первичная Global страница = **1 HTTP GET**, cache hit = 0. В 0.3.0 после её показа добавлено обогащение (бюджет ниже); аватары не загружаются. В 0.4.0 добавлена личная строка (бюджет ниже). Один HttpClient на menu scope, общий параллелизм 1, debounce 150 ms. До 32 успешных primary pages, TTL 2 минуты. Immutable LeaderboardQuery включает provider/map hash/difficulty/mode/context/scope/page/page size/player selection. Scope=global, count=10, PlayerId=null; BL context=general, SS context=realm-2. Refresh инвалидирует текущий primary query, personal query и secondary queries видимых игроков. Cooldown раздельный по трём провайдерам; ошибка AS/SS не блокирует остальные сервисы.

Кеш принадлежит menu scope; UI дополнительно очищает его при скрытии/деактивации, чтобы возврат из gameplay не показывал старую страницу после отправки оригинальными модами. Запросы отменяются; generation guard запрещает позднюю публикацию и помещение устаревшего ответа в кеш. Ошибки не кешируются. Фоновый polling и автоматическое обновление после появления AS отсутствуют.

### Персональные и пакетные запросы

В закреплённом ScoreController найдены `GET /score/{playerID}/{hash}/{diff}/{mode}?leaderboardContext=...` и `GET /score/{leaderboardContext}/{playerID}/{hash}/{diff}/{mode}`, а также v3 `around`. Первый маршрут с General реализован и проверен в 0.3.0 ниже. Остальные варианты не используются. Пакет произвольных player IDs для map в просмотренных score endpoints не подтверждён.

## ScoreSaber — реализованный primary provider (0.2.0)

С 0.27.0 отдельный процессный клиент может выполнить Steam Game Auth и защищённое чтение hash scores. Обычные запросы Global/Country и Personal остаются публичными и делят cooldown с процессной сессией SS. На 1.40.8 отличается только допуск игрового Steam proof после BL. HTTP-контракт и лимиты чтения общие. [ScoreSaber Authentication](ss-authentication.md).

Источник: актуальная [официальная API documentation](https://scoresaber.com/api/docs/) со встроенной OpenAPI 3.0.0 (Scalar). `/api/swagger.json` вернул 404. [PC-mod commit 875564d](https://github.com/ScoreSaber/pc-mod/tree/875564d27c0989030c5202267ccf0ea9addcd87a) закреплён как исследовательский источник, не версия установленной DLL 3.4.2.

Опубликованная схема содержит GET endpoints:

- `/api/v2/leaderboards/hash/{hash}/{mode}/{difficulty}/scores`: hash maxLength 40, mode строка, difficulty integer; page default 1, limit default 12, max 100; sort=score/timeSet, sortDirection=asc/desc; realmId optional, default active realm; includePlayerScore относится к authenticated player.
- `/api/v2/leaderboards/{id}/scores`: аналогичная пагинация и сортировка; scope может зависеть от authenticated country/region, pivot=player/friends зависит от viewer. Для Global не включать эти фильтры без проверки.
- `/api/v2/players/{id}/scores/hash/{hash}/{mode}/{difficulty}`: endpoint результата конкретного игрока, optional realmId. Наличие маршрута не доказывает bulk-доступ.
- Legacy `/api/v1/leaderboard/by-hash/{hash}/info` и `/scores`: difficulty required integer, gameMode default SoloStandard, page default 1; friends — CSV ID (ограничение длины 6000), search по имени. **friends не является доказанным batch score lookup** и не используется для сопоставления по имени.

### Подтверждённый реальный read-only контракт

```text
GET https://scoresaber.com/api/v2/leaderboards/hash/{hash}/SoloStandard/{difficulty}/scores?page={page}&limit=10&sort=score&sortDirection=desc
```

Проверено без cookies, авторизации и вызовов оригинального SS. Тот же SHA1, ExpertPlus (difficulty=9): page=1 вернула `metadata {page:1,itemsPerPage:10,totalItems:912,totalPages:92}`, первая строка rank=1; реализованный provider успешно загрузил page=2 через explicit smoke test. Ранги/число результатов не закрепляются в fixtures как постоянные реальные значения.

| Поле | Семантика в реализованном provider |
|---|---|
| difficulty | Easy/Normal/Hard/Expert/ExpertPlus → 1/3/5/7/9, соответствует `BeatmapDifficultyMethods.DefaultRating` в фактической DataModels.dll 1.40.8, которую вызывает установленный SS. ExpertPlus=9 дополнительно подтверждено реальным info/scores. Route tests покрывают все значения; отдельные живые запросы для каждой сложности не выполнялись |
| mode | Только Standard → SoloStandard; остальные characteristic явно Unsupported до проверки mapping, без подмены на Standard |
| data[].id, player.id | Score/profile ID как точная строка из JSON string/integer; float отклоняется |
| player.name | Отображаемое имя, не ключ identity; playerNameInGame с разметкой игнорируется |
| modifiedScore, rank | Исходный score/rank, порядок data сохраняется; не рассчитываются из номера страницы |
| accuracy | Реальное значение 0.9732109946643411 в ответе — доля 0–1; никакого дополнительного запроса maxScore для вычисления процентов |
| pp | Реальный PP из SS; 0 остаётся фактическим 0, отсутствующее поле → unknown, без оценки |
| mods | Массив строк; сохраняется в собственную строку modifiers, исходный объект не удерживается |
| createdAt | ISO timestamp, сохраняется строкой без неявного преобразования в BL timeset |
| metadata | page/itemsPerPage сверяются с query, totalItems/totalPages проверяются на согласованность; не используется metadata.total из BL |

Ответ 404 переводится в Unsupported для map/difficulty, а не в нулевой PP или молчаливый BL fallback. 429/5xx/ошибки сети — Error; семантика timeout/Retry-After/response size общая с BL. Численные SS rate limits не подтверждены; искусственные 404/429/5xx тестируются mock transport.

**Историческое ограничение API до перехода на PPv3.** `GET /api/v2/realms` вернул Default realm id=1. Однако добавление `realmId=1` к scores URL дало HTTP 400 `REQUEST_VALIDATION_ERROR`, path=`realmId`, «expected number, received string». Query-параметр заявлен в схеме, но сервер в этой проверке его не привёл к number. BoardX его не отправляет и использует документированный серверный active realm. Context маркируется `active-realm` в query/cache/status, не выдаётся за General BL или гарантированный realm=1. Устойчивый выбор произвольного realm не реализован; изменение active realm сервером в пределах TTL не обнаруживается отдельным запросом. Refresh/скрытие инвалидируют кеш; автоматического polling realms нет.

Анонимный персональный score для Standard проверен и реализован в 0.3.0 ниже. Поддержка иных characteristic, произвольные realms и arbitrary-player batch остаются непроверенными. Адреса из старых исследований могут отличаться от текущих `/api/v1`/`v2`.

## AccSaber Reloaded — secondary provider (0.3.0)

Источник: [MapController commit b098761](https://github.com/accsaber/accsaber-reloaded-backend/blob/b0987612d31364c663adb64dc7bf876b0039e3bb/src/main/java/com/accsaber/backend/controller/map/MapController.java), [README того же commit](https://github.com/accsaber/accsaber-reloaded-backend/blob/b0987612d31364c663adb64dc7bf876b0039e3bb/README.md). Это текущий Reloaded backend; никаких предположений о совместимости старого AccSaber API/DLL.

Подтверждены статически GET endpoints:

- `/v1/maps/hash/{songHash}` с optional difficulty EASY/NORMAL/HARD/EXPERT/EXPERT_PLUS.
- `/v1/maps/difficulties/all` и `/v1/maps/difficulties/{difficultyId}`; difficultyId — UUID.
- `/v1/maps/difficulties/{difficultyId}/scores`, возвращает Spring `Page<ScoreResponse>`, Pageable default size=20, sort score DESC; optional country/search/relation/warId. Relation требует player token по описанию контроллера. В BoardX authorization не добавляется.
- `/v1/maps/difficulties/leaderboard/{leaderboardId}/scores`: принимает ровно один BL либо SS leaderboard ID, через сервис находит difficultyId.
- `/v1/maps/difficulties/leaderboard/{leaderboardId}/scores-around/{userId}`, default above=4/below=5; userId — Long на сервере, в BoardX должен остаться точной строкой.

Production base URL **https://api.accsaber.com/v1** подтверждён JS bundle официального [accsaber.com](https://accsaber.com). [OpenAPI](https://accsaber.com/v1/api-docs/public), `maps/difficulties?size=1`, одна score page и персональный score вернули 200 без авторизации. В BoardX выбран API host из frontend, а не автоматически server URL OpenAPI. Старый AccSaber API и установленная AccSaber.dll не используются. Лицензия backend не определена, код/ассеты не копируются.

Дополнительные закреплённые источники: [UserController](https://github.com/accsaber/accsaber-reloaded-backend/blob/b0987612d31364c663adb64dc7bf876b0039e3bb/src/main/java/com/accsaber/backend/controller/user/UserController.java), [ScoreQueryService](https://github.com/accsaber/accsaber-reloaded-backend/blob/b0987612d31364c663adb64dc7bf876b0039e3bb/src/main/java/com/accsaber/backend/service/score/ScoreQueryService.java), [ScoreResponse](https://github.com/accsaber/accsaber-reloaded-backend/blob/b0987612d31364c663adb64dc7bf876b0039e3bb/src/main/java/com/accsaber/backend/model/dto/response/score/ScoreResponse.java). GET users/maps разрешены анонимно в SecurityConfig; реальный personal GET дополнительно это подтвердил.

## Персональные результаты и provenance (0.3.0)

Три маршрута проверены реальным anonymous GET и реализованы без cookies, auth tokens и рейтинговых DLL:

```text
BL GET https://api.beatleader.com/score/{playerId}/{hash}/{diff}/{mode}?leaderboardContext=General
SS GET https://scoresaber.com/api/v2/players/{playerId}/scores/hash/{hash}/SoloStandard/{difficultyCode}
AS GET https://api.accsaber.com/v1/users/{userId}/scores/by-hash/{hash}?difficulty={AS_DIFFICULTY}&characteristic={mode}
```

Smoke-map: `8f0291484cd2dc2673253cb0f0689166e89fa79d`, ExpertPlus, Standard. Explicit LiveSecondaryProviders получает BL page и по одному personal GET трёх сервисов для одного возвращённого ID: четыре запроса. Fixtures искусственные и обезличенные; массовое обогащение публичного рейтинга в тестах не выполняется.

| Сервис | Контракт результата |
|---|---|
| BL | Одиночный объект: id/playerId — точные string/integer ID; modifiedScore, accuracy 0–1, pp, timeset, modifiers. В raw score нет withPp: берётся фактический pp, включая 0. validForGeneral=false либо banned=true → Unsupported. При наличии player.id проверяется согласованность с playerId. Платформа только из player.platform |
| SS | Одиночный объект той же формы score, что на странице; общий ParseScore без сериализации искусственной page. accuracy 0–1, фактический pp, player.id, createdAt, mods. Active-realm и Standard-only mapping сохранены |
| AS | id — UUID, userId — точная строка из string/integer JSON; songHash/difficulty/characteristic сверяются с query. AS_DIFFICULTY: EASY/NORMAL/HARD/EXPERT/EXPERT_PLUS. Берётся **ap**, не weightedAp; accuracy 0–1, score, timeSet, modifierIds (не интерпретируются как коды BL/SS). active!=true или partial!=false → Unsupported |

AS blScoreId/ssScoreId сохраняются без потери точности, но соответствие прохождения остаётся Unknown. Правила обновления связей при синхронизации/замене score не исследованы достаточно для доказательства тождества прохождения. Одинаковые accuracy/score/время не считаются доказательством.

AS endpoint принимает Java Long. Формат ID валидируется, но строка не переписывается: нет удаления ведущих нулей и определения платформы по диапазону. ScoreQueryService канонизирует userId через resolvePrimaryUserId. Если возвращённый ID отличается от первичного, выводится IdentityMismatch; AP не приписывается другому аккаунту молча. BL тоже может вернуть канонический профиль. См. [player-identity.md](player-identity.md).

404 personal lookup — «для этого ID/карты результат не возвращён», не доказанное отсутствие аккаунта. Это NotFound, отдельно от Error, Unsupported, IdentityMismatch и UnknownMetric. Ошибки не превращаются в 0 PP/AP и не сбрасывают primary page.

В закреплённом [RateLimitFilter](https://github.com/accsaber/accsaber-reloaded-backend/blob/b0987612d31364c663adb64dc7bf876b0039e3bb/src/main/java/com/accsaber/backend/config/RateLimitFilter.java) AS default capacity=400, reset=60 секунд, заголовок X-Rate-Limit-Remaining. Это конфигурируемый default, не гарантия production-квоты. 404/429/5xx проверяются mock tests, не провоцируются на публичном API; общий transport учитывает Retry-After.

## Ограниченная стратегия обогащения (0.3.0)

В просмотренных контрактах BL/SS/AS публичный batch lookup для произвольных игроков карты не подтверждён. AS users/{id}/scores/all — все карты одного игрока, не подходящий batch; BoardX его не вызывает. Вторичные top-N не сканируются.

После primary отображаются до 10 строк: при BL — SS PP + AS AP, при SS — BL PP + AS AP. До **20 personal GET**. В 0.3.1 добавлен один cold SS metadata GET: максимум **22 GET вместе с primary**, а на unranked SS secondary — до 12 (primary + metadata + 10 AS). Это ограниченный N+1, не его устранение. Dedup по SecondaryQuery(provider/map/context/scope=player-best/raw player ID) внутри страницы включает ошибки/404. Положительные результаты кешируются до 256 entries, TTL 2 минуты; 404/ошибки не кешируются между загрузками. Refresh инвалидирует secondary queries текущих игроков и SS status cache, Hide/ClearCache очищает таблицы/secondary cache.

Общий параллелизм 1; secondary loading начинается после немедленной публикации primary. Бюджет enrichment — 30 секунд **после** primary, timeout запроса — 15 секунд. При исчерпании бюджета завершённые ячейки сохраняются, остальные Error. При 429/5xx/network outage provider больше не запрашивается до конца текущей загрузки страницы; действующие кешированные результаты остальных игроков всё равно используются. Нет автоматического retry/polling.

Смена карты/страницы/источника и Hide отменяют операцию. Перед кешированием/публикацией проверяется cancellation; session generation отбрасывает даже ответы транспорта, игнорирующего отмену. Secondary ошибки не заменяют primary State/Page. Обновляются EnrichmentSnapshot и две вторичные колонки; первичные объекты/ранги/порядок/accuracy не перестраиваются. Debug-лог содержит provider/context/map/status/cache без player ID и содержимого профилей.

## Звёзды BL (0.7.0)

С 0.8.9 Refresh удаляет из кеша BL только метаданные выбранной карты, сложности и режима. Для других контекстов остаётся прежний TTL. Ответы, начатые до Refresh, по-прежнему защищены общим поколением кеша. Тест проверяет переход на ещё не загруженную страницу другой карты после Refresh.

С 0.8.3 подсказка строки состояния BL показывает источник, сложность, режим, статус и звёзды из текущей страницы. Во время загрузки она сообщает об ожидании ответа. Для подсказки используется существующий блок внутри границ таблицы, данные берутся из памяти.

С 0.8.2 после показа строк футер BL отображает `map info loading…` до завершения запроса. Если по его завершении нет ни статуса, ни звёзд, отображается `map info unavailable`. При сбое запроса сохраняется та же страница результатов. Личная строка и вторичные запросы запускаются по прежней схеме.

С 0.8.1 при промахе кеша метаданных BoardX показывает строки BL и пагинацию после ответа scores. Статус и звёзды дополняют ту же страницу после metadata GET. Публикация обоих ответов проверяет актуальность выбранной карты и страницы. При попадании в кеш метаданных страница показывается сразу вместе со статусом и звёздами. Личный результат и обогащение по-прежнему запускаются после завершения запроса метаданных. Бюджет запросов прежний.

С 0.8.0 в той же строке показывается `difficulty.status`, включая карты без звёзд. Целочисленные значения 0–7 соответствуют Unranked, Nominated, Qualified, Ranked, Unrankable, Outdated, Event и OST согласно [перечислению официального клиента BeatLeader](https://github.com/BeatLeader/beatleader-mod/blob/3beb784a3ab36b7c113d4cb80a8acc8448bdb69c/Source/2_Core/Models/API/BeatLeader/RankedStatus.cs). Другие числовые значения отображаются как неизвестный статус. Отсутствующий статус оставляет доступные звёзды. Статус и звёзды используют один ответ и общий кеш. Правила применимости PP по-прежнему определяются контрактом результатов.

С 0.7.1 успешные значения хранятся в отдельном кеше на 32 контекста карты с TTL 2 минуты. Переход на ещё не загруженную страницу той же карты использует это значение в пределах TTL. Refresh для BL очищает кеш звёзд и сохранённые страницы выбранного контекста. Ответ, начатый до очистки, не заполняет новый кеш. Запросы, которые одновременно обнаружили пустой кеш, могут обратиться к API отдельно.

При загрузке первичной страницы BL после scores GET выполняется публичный GET `/leaderboard/{hash}/{difficulty}/{mode}`. Ответ проверен на ExpertPlus/Standard карты `9102a2152ed870745006858ea037818f6a1eae81`. Перед показом проверяются `song.hash`, `difficulty.difficultyName` и `difficulty.modeName`. Строка состояния показывает конечное положительное `difficulty.stars` с подписью BL. Числовой статус BL требует отдельной проверки и пока не отображается.

Запрос использует общий HTTP gate и лимит ожидания 2 секунды, включая очередь. Ошибка метаданных оставляет страницу доступной. Результат хранится вместе со страницей в её кеше. Холодная загрузка другой страницы требует отдельного GET метаданных, поэтому максимальный бюджет BL primary увеличивается на один запрос. Внешняя отмена прерывает загрузку.

## Метаданные SS в UI (0.6.0)

С 0.8.10 Refresh выбранной карты удаляет метаданные SS и зависимые записи SS из кешей страниц, личных результатов и вторичных показателей только для текущего хеша, сложности и режима. Это применяется и при первичном BL, где SS используется для вторичного PP. После изменения статуса карты ранее загруженные страницы SS заново определяют применимость PP.

Используется тот же существующий metadata GET `/api/v2/leaderboards/hash/{hash}/SoloStandard/{difficultyCode}`. Новых сетевых обращений нет. Immutable ScoreSaberMapMetadata хранит provider=ScoreSaber, выбранную MapContext, context=active-realm, исходный `realm.leaderboardStatus`, числовой `realm.stars` и RetrievedAt. Metadata cache остаётся 32 contexts/2 минуты, с прежним gate/поколением ClearCache. Global page хранит ссылку на snapshot; attach к другой карте или BL query запрещён. Pager не делает повторный metadata GET при действующем кеше.

RANKED/UNRANKED/QUALIFIED/LOVED различаются при отображении. PP applicability остаётся прежней: только RANKED, остальные известные статусы не разрешают PP. В UI stars показываются только для RANKED и конечного положительного числового значения. Отсутствующее/нулевое/отрицательное/NaN/Infinity/строковое stars не превращается в `0.0 stars` и не уничтожает ranking status или primary scores. Исходный корректный ReportedStars сохраняется, даже когда неприменим для показа. Значения не пересчитываются и не используются как BL/AS рейтинг; F2 — только формат UI.

Строка состояния SS содержит статус и звёзды, включая пустую таблицу; приватная подсказка указывает ScoreSaber/active realm и отдельную шкалу. Unknown metadata/сбой не трактуется как unranked; сохранён PP unknown. Realm остаётся серверным active realm, не закреплённым пользователем ID. BL/AS map metadata не добавлялись, из PP строки ranked status не выводится.

Один explicit LiveMapMetadata GET подтвердил реальный RANKED и положительный realm.stars на проверочной карте `9102a2152ed870745006858ea037818f6a1eae81/ExpertPlus/Standard`. Это проверка REST, а не игрового UI. Тесты покрывают разбор под ru-RU culture, статусы, optional stars, изоляцию provider/map и повторное использование metadata на странице 2/Refresh.

## Вторичные показатели личной строки (0.5.0)

Новых API endpoints или auth нет. Подтверждённый personal primary score вне текущей страницы передаётся существующему SecondaryEnricher как одна приватная строка: до двух lookup, другой BL/SS + AS. Исходная Global page не изменяется. Если игрок уже на странице, дополнительных primary/secondary запросов нет. Тот же SecondaryQuery/cache (256 entries, TTL 2 минуты), exact-ID/platform checks, Unranked suppression и Retry-After; Refresh инвалидирует personal secondary queries, Hide/смена контекста запрещают позднюю публикацию и кеширование.

Максимум на cold ranked загрузку с внестраничным игроком: 25 HTTP GET (primary + SS metadata + 20 page secondary + personal primary + 2 personal secondary). При BL primary и SS unranked — до 14 (SS personal PP запросы пропускаются; остаются 10 page AS и один personal AS). Неизвестный SS metadata status может потребовать дополнительной проверки для personal primary, как описано ниже. Это пределы кода при успешных ответах, не гарантия квоты сервиса. Таймауты/ошибки могут уменьшить число обращений.

Внестраничное personal enrichment запускается сразу после получения проверенного personal score, одновременно с page enrichment; HTTP transport по-прежнему исполняет только один запрос. Отдельный budget до 30 секунд для двух personal secondary, независимо от 30 секунд page enrichment; персональный budget отсчитывается после получения primary personal score. Следовательно, завершение всей загрузки не гарантируется за 30 секунд. Нет polling/авторетраев; 429 cooldown общий для обращений к одному провайдеру. UI публикует исходную страницу и personal primary до secondary, ошибки вторичных сервисов их не скрывают.

Конкурентные cold SS metadata обращения сериализуются с повторной проверкой кеша: успешный известный статус требует одного GET для page/personal ветвей, а не двух. Отмена ожидающего не отменяет владельца запроса; Refresh/ClearCache увеличивает поколение, поэтому уже выполнявшийся ответ не заполняет очищенный кеш. Unknown не кешируется и может проверяться повторно; это не обещание единственного metadata GET при неизвестном статусе/сбоях.

## Личный первичный результат (0.4.0)

Используются уже проверенные personal endpoints BL/SS, без auth или изменения Global player selection. Exact ID на текущей странице: 0 дополнительных GET. Вне страницы: не более одного personal GET первичного сервиса; кеш до 32 query/2 минуты. На ranked-странице максимальный холодный бюджет становится 23 GET (primary + SS metadata + 20 secondary + personal), при BL primary с SS unranked — до 13. Для SS primary metadata уже загружена перед показом страницы; при неизвестном/ошибочном статусе personal может дополнительно повторно проверить metadata, не превращая Unknown в Unranked. Публичная квота этим бюджетом не гарантируется.

Личный SS lookup разрешён также на unranked/unknown: сохраняет score/rank/accuracy, возвращает PP=null. Secondary SS lookup по-прежнему требует RANKED и пропускается на unranked. Обе операции используют один экземпляр metadata cache и общий transport/cooldown. Запросы personal и enrichment запускаются после показа primary, но HTTP gate остаётся 1. Secondary budget остаётся 30 секунд; отдельный personal GET имеет transport timeout 15 секунд, чтение локального UserInfo — предел 10 секунд. Все операции отменяются при Hide/смене контекста.

Explicit LivePersonalScore выполнил четыре анонимных GET: BL page, BL personal, SS metadata, SS personal на unranked карте. Подтверждены исходный rank, точный возвращённый ID, score/accuracy и отсутствие SS PP. Это не тест локального Steam аккаунта или UI.

## Исправление применимости SS PP (0.3.1)

Проверен anonymous `GET /api/v2/leaderboards/hash/{hash}/SoloStandard/{difficultyCode}` **без** realmId query. Рейтинговый статус находится в `realm.leaderboardStatus`, а не `ranked` или `status` на верхнем уровне. Map hash, difficulty и gameMode проверяются перед использованием metadata. RANKED разрешает PP; UNRANKED/QUALIFIED/LOVED → PP неприменим; неизвестное значение → Unknown, без угадывания по pp/stars. Source map `1cc0ccb40969d5bdf1631930cb3119f4f89c3722`, Easy/Standard, реально вернула UNRANKED.

Один bounded status cache (32 карты, TTL 2 минуты) используется primary и secondary клиентами SS. Для unranked secondary personal lookup не выполняется, а primary score/accuracy/rank сохраняются с PP=null. При ошибке metadata primary таблица остаётся доступна с PP unknown. Нулевой PP на подтверждённо RANKED остаётся числом; тесты проверяют оба случая. Active-realm ограничение/невозможность pin realmId не изменились. Metadata запрос первичного SS входит в его загрузку и при сбое может добавить время до request timeout; он не блокирует Unity main thread и отменяется со всей сессией.

## Метаданные и Page-first в 0.10.0

| Провайдер | Проверенный источник метаданных | Global Top 100 и численность |
| --- | --- | --- |
| BL | `GET /leaderboard/{hash}/{difficulty}/{mode}`: `song.hash`, точные поля карты в `difficulty`, `status`, `stars`. Qualified допускает Raw PP и получает часовой TTL. Nominated также имеет часовой TTL. | `GET /v3/scores/{hash}/{difficulty}/{mode}/general/global/page?player=&page=1&count=100` вернул `itemsPerPage=100`. Для PP сохраняется проверка `withPp`, численность берётся из `metadata.total`. |
| SS | `GET /api/v2/leaderboards/hash/{hash}/SoloStandard/{difficulty}`: `realm.leaderboardStatus` и `realm.stars`. Qualified не даёт PP, кешируется на час. Непроверенные characteristic остаются Unknown. | `/scores?page=1&limit=100&sort=score&sortDirection=desc` вернул 100 строк. `metadata.totalItems` относится к запрошенной таблице. Корневой `totalScores` ответа метаданных отличался от него (916 против 912 в проверке), и как численность выборки не используется. |
| AS Reloaded | `GET /v1/maps/hash/{hash}?difficulty={difficulty}`: `songHash`, `difficulties[]`, точное совпадение `difficulty` и `characteristic`, `rankedAt`, `complexity` и UUID `id`. Complexity отображается в собственной шкале AS. | `GET /v1/maps/difficulties/{id}/scores?page=0&size=100&sort=score,desc` вернул 100 строк. Проверены `content`, `totalElements`, `active` и `partial`. `statistics.totalScores` совпал с `totalElements` в проверенной выборке AS (504). |

Точные metadata GET всех трёх провайдеров вернули 404 на отсутствующем хеше. Подтверждение относится к запросу метаданных карты. 404 персонального запроса по-прежнему означает отсутствие результата этого игрока.

Источники семантики сложности и PP: [BeatLeader Ranked System](https://beatleader.wiki/en/ranking/PP), [AccSaber Complexity & Reweights](https://www.accsaber.com/wiki/complexity-and-reweights), [AccSaber MapController](https://github.com/accsaber/accsaber-reloaded-backend/blob/master/src/main/java/com/accsaber/backend/controller/map/MapController.java).

BoardX использует Scope Global. На холодном кеше допускается одна Top 100 на видимый вторичный рейтинг с подтверждёнными PP/AP. Точный ID и платформа сверяются прежним механизмом. Игроки вне страницы идут в Personal fallback. Relative 100 не запускается для Global. BL и AS публикуют around-маршруты, а эквивалентный SS v2 route и одинаковая семантика окна для трёх провайдеров не подтверждены. Реализация отдельного Relative Scope требует этой проверки.

## Блочная загрузка 0.11.3

BL и SS запрашивают сетевые блоки по 100. Общий кеш хранит до 16 блоков на две минуты, каждый блок индексирует своих игроков. Первичная выдача нарезает строки по 10 и сохраняет исходный rank. Вторичное обогащение проверяет кеш персональных результатов и общий индекс. Загруженная как вторичный Top 100 страница BL/SS может затем использоваться в качестве первичного блока. В AS первичного режима пока нет. Его окна Top/Relative хранятся в ограниченном кеше обогащения. Shadow использует эту же сессию.

Для страниц Global после десятой BL поддерживает анонимный `/general/global/around?player={id}&page=1&count=100`. AS поддерживает анонимный `/scores-around/{userId}?above=49&below=50` по BL/SS leaderboard ID. Оба маршрута проверены публичными GET. В тесте у верхней границы оба вернули 100 строк, AS сдвинул окно вниз. Якорь берётся из первой видимой строки. При отсутствии якоря в ответе окно не используется. ScoreSaber v2 документирует pivot вокруг авторизованного пользователя. BoardX остаётся анонимным и использует Personal fallback. Сохранённые AS-метаданные старой версии могут потребовать Refresh для получения ID окна. [Документация ScoreSaber](https://scoresaber.com/api/docs/).

В production результаты сериализуются внутри каждого провайдера. Метаданные имеют отдельную очередь на провайдера и общий с результатами cooldown. Смена карты и выход из меню отменяют запросы по прежним правилам. Политику завершения отправленных запросов метаданных оцениваем после нового игрового сбора.

### Данные для сопоставления прохождений в 0.14.0

С 0.14.1 отсутствующее поле или явный JSON null в `mods` (SS) и `modifierIds` (AS) означают неизвестный список, а пустой массив означает известный список без модификаторов. Значение другого типа или массив с нестроковым элементом приводит к `JsonException`.

| Провайдер | Базовые очки | Сопоставимое время | Дополнительные поля |
| --- | --- | --- | --- |
| BeatLeader | `baseScore` | `timepost`, Unix seconds | `maxCombo`, bad cuts, misses, bombs, walls, pauses, строка модификаторов |
| ScoreSaber | `unmodifiedScore` | `createdAt`, ISO 8601 с часовым поясом | `maxCombo`, bad cuts, missed notes, массив модификаторов при наличии |
| AccSaber Reloaded | `scoreNoMods` | `timeSet`, ISO 8601 с часовым поясом | `maxCombo`, misses, bomb hits, wall hits, pauses, UUID модификаторов, `blScoreId`, `ssScoreId` |

Неполные ответы сохраняют отсутствующие поля пустыми. UUID AccSaber Reloaded не сравниваются с обозначениями BL и SS. Ссылки AS хранятся как исходные ID. Сопоставимое время хранится отдельно от UI Time и времени получения данных. [Правила сопоставления](play-matching.md).

## AccSaber Reloaded Player Profile в 0.23.4

Публичный `GET /v1/users/{id}?statistics=true` вернул 200 без авторизации. Корневой `id` совпал с ID из публичной таблицы. `country` находится рядом с `statistics[]`. Для Overall используется UUID `b0000000-0000-0000-0000-000000000005`, подтверждённый каталогом. Из выбранной записи BoardX читает `ranking`, `countryRanking`, `ap` и `updatedAt`. Её `userId` должен совпадать с корневым `id`. На проверенном профиле все четыре значения совпали с прежним `GET /v1/users/{id}/statistics?category=overall`. [Публичный каталог Overall](https://api.accsaber.com/v1/categories/overall) · [Исходники сервера](https://github.com/accsaber/accsaber-reloaded-backend).

На одном профиле тела ответов составили 394 и 17 749 байт соответственно. Второй профиль вернул 2 215 байт новым маршрутом, поле `clan` отсутствовало. Парсер допускает отсутствующие или null страну, массив статистики и метрики. Штатное обновление содержит один запрос AS. Каталог категорий использован при проверке контракта.

Публичный ответ также содержит `name`, `avatarUrl`, `cdnAvatarUrl`, `xpRanking`, `xpCountryRanking` и `levelData` с `level`, `progressPercent`, `title`, `xpForCurrentLevel`, `xpForNextLevel`. Запись статистики содержит `scoreXp`. Схема описывает также `totalXp`, `totalScoreXp`, `totalMilestoneXp` и `totalMilestoneSetBonusXp`. В проверенном полном публичном ответе эти поля отсутствовали. BoardX 0.23.4 использует страну и AP-метрики, данные Level/XP оставляет для будущей задачи.
