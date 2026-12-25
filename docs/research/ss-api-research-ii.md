# SS API Research II — Country Pivot Metadata

**Country pivot не дал точной обычной страницы.** На WAKE UP фактическая позиция You в Country — **20**. `pivot=player` с размерами **9** и **18** вернул окна **17–25** и **12–29**. В обоих ответах `metadata.page=1`, хотя обычные страницы владельца — **3** и **2**. Метаданные не содержат абсолютного смещения или scoped ordinal. Оба окна невыравнены и непригодны для обычного кеша. Одноразовый live-прогон и очистка завершены. [Обезличенный агрегат](ss-api-research-ii/runtime-1.44.1.json).

Цель опыта — выяснить, позволяет ли один `pivot=player&scope=country` определить обычную страницу с текущим игроком. Отдельная проверка устанавливает, совпадает ли само окно с обычным срезом, пригодным для кеша. Оба вывода относятся только к наблюдавшимся размерам.

## Исходные данные

- В оригинальном ScoreSaber владелец открыл Around You на Gee Hard / Standard. На снимке зеркального окна видны позиции **154–163** вокруг своего Global rank **158**. Обычная страница 16 содержит позиции **151–160**. Это наблюдение игрового интерфейса, без нового HTTP-замера. Global pivot повторно не исследуется.
- В [предыдущей матрице](ss-api-research.md) `playerScore.rank` и raw row rank совпали с Global rank в Country и Friends. Country pivot на Gee вернул `page=1`, `totalItems=10` и тот же порядок всех 10 строк, что и обычная Country-выдача. Одностраничный контекст давал одинаковый результат при обеих интерпретациях окна. [Архив агрегатов](ss-api-research/runtime-1.44.1.json).
- В сохранённом OpenAPI для hash route `pivot=player` описан как центрирование вокруг авторизованного viewer. В схеме metadata перечислены `page`, `itemsPerPage`, `totalItems`, `totalPages`. Применимого обещания о page владельца или абсолютном offset в этой схеме нет. Собранные URL используют порядок/семантику рабочего клиента предыдущего опыта: фиксированные map/mode/difficulty, page и limit, score-desc, `realmId=1`, `includePlayerScore=true`, `scope=country`, затем `pivot=player` для Q2/Q3. Hide NA Off задаётся отсутствием `hideNA`, как раньше. Документация повторно по сети не загружалась.
- Обычный [блок кеша BoardX](../../src/BoardX.Core/LeaderboardBlockCache.cs) — 100 строк, визуальная [таблица](../scopes-shadow.md) — 10. Точная позиция берётся в совместимом контексте `provider/map/difficulty/realm/sort/scope/filter/owner`. В текущей работе production размер, TTL и сборочные настройки сохранены. [REST-контракты](../api-contracts.md) · [Research I](ss-authentication-research-i.md) · [Authentication Research II](ss-authentication-research-ii.md).

## Контроль и гипотезы

**MATT DOE — WAKE UP** (`cbcf`), hash `8a1df046ce6737d7199676990fc19b78e067a3eb`, лидерборд `283461`, Expert+ / Standard (`SoloStandard/9`), realm 1. До прогона в зеркальном окне сверены обычные страницы Country: десять строк на первой, You десятый на второй. Владелец подтвердил Hide NA Off и работу BeatLeader и BoardX. Q1 независимо подтвердил ordinal **20**, raw Global rank строки и `playerScore` — **768**.

При ordinal 20 окно с limit 9 различает три гипотезы, если первой будет строка около ordinal 16. Тогда страницы владельца, начала окна и запрошенная будут 3, 2 и 1. При limit 18 и начале около ordinal 12 соответствующие значения — 2, 1 и 1. Второй размер независимо проверяет owner-page, хотя start-page и request-page в нём могут совпасть. Начала окон в этих примерах условные. После Q1 expected page и диапазоны пересчитываются по свежему ordinal и total. Если диапазон pivot выходит за первую сотню, агрегат отмечает границу эталона и не вычисляет ненаблюдавшийся ordinal.

| Шаг | Запрос `page / limit` | `page / itemsPerPage / totalItems / totalPages` | Строк в `data` / окно ordinal | You в окне, 1-based | Обычная страница владельца / начала окна | Совпадает с обычным срезом владельца | HTTP / мс / байты |
|---|---|---|---|---|---|---|---|
| Q1, обычный Country | `1 / 100` | `1 / 100 / 129 / 2` | `100 / 1–100` | 20 | `1 / 1` | Да, эталон | `200 / 417 / 65 575` |
| Q2, pivot Country | `1 / 9` | `1 / 9 / 129 / 15` | `9 / 17–25` | 4 | `3 / 2` | Нет, ordinary `19–27` | `200 / 355 / 6 583` |
| Q3, pivot Country | `1 / 18` | `1 / 18 / 129 / 8` | `18 / 12–29` | 9 | `2 / 1` | Нет, ordinary `19–36` | `200 / 445 / 12 470` |

В Q2 и Q3 все строки совпали с непрерывными срезами Q1 по порядку, идентичности и modified score. `playerScore` совпал со строкой You и эталоном, raw rank во всех ответах — 768. Ties в наблюдавшихся строках нет. `totalItems=129` описывал полный Country, `totalPages` совпал с округлением вверх по запрошенному limit, а `itemsPerPage` и число строк совпали с limit для обоих pivot. В metadata присутствовали только четыре поля таблицы. Абсолютные диапазоны 17–25 и 12–29 установлены только сопоставлением с Q1. Одного pivot-ответа для их восстановления не хватило.

Q1 проверяет page/limit/total/count и нормальный порядок score-desc, отсутствие дубликатов и страну совпадающих срезов. Точный Steam ID берётся из game provider и независимо сверяется с игровым Steam ID. Q1 требует тот же viewer ID и совпадение Score ID и modifiedScore его обычной строки с `playerScore`. Это свежая проверка identity и score в пределах выбранного сценария без отдельного Personal GET. Если You отсутствует или обычный эталон противоречив, статус Inconclusive и Q2/Q3 не отправляются.

Q2 и Q3 измеряют фактические metadata, raw rank, наличие You и его индекс внутри окна. По точным Score IDs/identity/modifiedScore окно сверяется с Q1. Синтетически не навязываются `metadata.page == request.page`, размер ordinary-среза или номер страницы владельца. В агрегат попадают числовые стандартные поля, типы обнаруженных безопасных имён дополнительных полей и только числовые значения известных позиционных полей. Произвольные значения и секреты отбрасываются. Позиционные кандидаты проверяются для обоих размеров, с моделями 0-based/1-based owner и window start. Для window start индекс You в `data` даёт локальное смещение, а Q1 используется только для независимой верификации. При неоднозначной интерпретации поля точная позиция остаётся неподтверждённой.

**Классификация — Pivot-relative/request page.** Q2 различил три модели: ответ `1`, страница начала окна `2`, страница владельца `3`. Q3 исключил owner-page, но сам по себе не разделяет start-page и request-page: оба имеют значение `1`. Поскольку запросили только page 1, точное различие между эхом параметра и нумерацией pivot-страниц остаётся открытым. Для BoardX обе модели дают один результат: обычная страница владельца из ответа не следует. Оба окна стартовали вне ordinary boundary. Размеры `9/18` различают гипотезы на позиции 20, но не подтверждают поведение production-размеров `10/100` или переход за реальную первую сотню.

## Состояние среды и офлайн-проверки

Проверка 25.12.2026. База BoardX `a52641f1176d69e896e8fa4e1e12d667a5f7e67b`, версия `0.26.4`. Пользовательское изменение `tools/Pack-BoardX.ps1` сохранено. Сборки оригинальных модов и Steam provider совпадают с проверенным прошлым опытом.

| 1.44.1 | MVID | SHA-256 |
|---|---|---|
| ScoreSaber `3.5.7.0` | `491ba943-15a3-41bb-8ad8-49c01531fc6d` | `BEB0B50B6DAD0DF5657785A7F3B09840CBFD8FB177C788ACF9C6E4C973AD0C94` |
| ScoreSaber PDB | — | `E627DD5DE5EC312B55CE84F03A88E7D20C2B49B294FA16D0C878F6E4FE6C4B8A` |
| BoardX | `49ad21d8-8c69-41e8-ba37-bfaa1eeb0979` | `853F0DCA81012AEC2C2BD9637931F8A1872323D679BB592C3DDB2173D6E1E7DF` |
| BeatLeader | `0be88962-0ba2-495c-80c5-418ad15078c1` | `0192324D8E88848E73A3CFC0ED4CC21A89A7C42E7271FD9778D661C5BB5E3081` |
| Steam provider | `567f213d-f172-4441-be1d-cceff1e439ec` | `0893E79D29ED2CE3CDA224084EE2E5FD14A2D49EC23EF79671A39395C754033A` |
| Platform Core | `646c1b72-258d-4459-8872-c8b792a4decf` | `69EAA4D8EEFA22B051244BE7C41C3C8565BADD036CF09EA7F2F5ADCE539FD2DA` |
| `BoardX.SSCountryPivotResearch.dll` | `c7db41ad-825e-4901-9549-355fc507b81a` | `1B4649FA2C43C0ED7ECE4852E80F70ADD9667BBBE4F6016AEC345B970B8B3D58` |

Готовый DLL в `docs/research/ss-api-research-ii/bin/Release/netstandard2.1/BoardX.SSCountryPivotResearch.dll`. MSBuild завершил Release с 0 ошибок и одним предупреждением MSB3277 о транзитивных версиях `System.Net.Http`, как у прежнего probe. Код использует прежний menu/provider flow с узким ассинхронным транспортом. [Проект probe](ss-api-research-ii/BoardX.SSCountryPivotResearch.csproj) · [Supervisor](ss-api-research-ii/supervise.ps1).

| Проверка | Статус |
|---|---|
| Синтетика матрицы | Passed, 78 проверок. Включает owner/start/request page, aligned/centered, маленький total, edge window, изменение ordinal/ранга, недостаточный эталон, несовпадение viewer/score, нестабильный порядок ties, точные URL, отказ `400/401/403/404/429`, redirect, timeout, cap, owner/Friends guard, отсутствие повтора. |
| Production BoardX с исключёнными Live | Passed, 780 из 780. |
| Локальный Release и `Inspect` | Passed. SHA/MVID подтверждены, оригинальные файлы совпали, probe отсутствует в Plugins/Pending, выделенного manifest-каталога нет. |
| 1.44.1 live, ручная baseline, обмен и матрица | Passed. 1 proof, 1 Game Auth POST `201` (836 мс, 100 байт), 3 scores GET `200`, 0 публичных GET, 0 повторов. Все фазы сверены с одним PID, run ID, MVID и SHA. |
| Сосуществование в наблюдавшемся контексте | Passed. Владелец подтвердил, что штатные таблицы продолжают открываться. Локальный набор Steam Friends из 9 человек остался тем же. Серверные membership и session lifecycle отдельно не проверялись. |
| Cleanup в игровой установке | Passed. После штатного выхода supervisor удалил временную DLL и выделенные файлы прогона. Active/Pending probe и каталог manifest отсутствуют. Хеши исходных DLL/PDB и платформенных DLL совпали. |
| 1.40.8 | Not Tested, установка не затрагивалась. |

```powershell
dotnet run --project docs/research/ss-api-research-ii/offline -c Release -p:NuGetAudit=false "-p:RestoreSources=$env:USERPROFILE/.nuget/packages"
dotnet test tests/BoardX.Tests/BoardX.Tests.csproj -c Release --no-restore --filter 'FullyQualifiedName!~Live'
dotnet build docs/research/ss-api-research-ii -c Release --no-restore -p:GameVersion=1.44.1 -p:GameRoot='<установка 1.44.1>' -p:NuGetAudit=false
```

Первичный restore DLL использовал `-p:RestoreSources` с локальным NuGet-кешем. `Inspect` выполнялся для собранной DLL через supervisor с указанием той же установки.

## Воспроизводимость и ручная приёмка

1. При явном согласии владельца в голосовом сеансе с доступом к окну игры supervisor проверяет окружение, ставит в IPA/Pending только исследовательскую DLL. Владелец штатно открывает 1.44.1. После проверки одного PID и fingerprint supervisor создаёт одноразовый manifest на 15 минут. У `Stage` и `Arm` есть явный флаг `-LiveAuthorized`.
2. Владелец показывает обычный Country на WAKE UP Expert+ / Standard и исходное состояние BL, SS и BoardX. Сверяются realm, Hide NA Off и наблюдаемая позиция. **Prepare local checks** захватывает manifest и проверяет Steam owner без обращения к API.
3. После подтверждения baseline и согласия на одну попытку владелец нажимает **Tables checked: run once**. Начинается один игровой proof, один Game Auth POST, затем Q1, Q2 и Q3 последовательно при штатном прохождении. Список друзей от игрового provider сравнивается со стабильным локальным Steam readout до и после proof. Абсолютный лимит — один proof, один POST, три scores GET, ноль публичных GET, повторов и дополнительных игр. Timeout каждого запроса — 10 с, cap — 2 МиБ. Auth и авторизованный GET используют точный HTTPS origin, фиксированные маршруты и отдельный handler без cookies/default credentials/redirects; сессия только в памяти. Ошибка HTTP, timeout, смена owner/сцены, неподтверждённый viewer, изменившийся список или непригодный Q1 прекращают матрицу, без recovery.
4. После матрицы сверить штатные таблицы и нажать **Recheck Steam Friends after the run**. Supervisor связывает обезличенный результат с PID/run/MVID/SHA. После штатного выхода удаляет только собственные DLL и файлы manifest/claim/results. Сверяет SHA штатных DLL/PDB. Перенести в репозиторий только обезличенный итог рядом с отчётом, без сырого тела, идентификаторов участников и credentials.

Владелец возобновил опыт голосом, запустил игру, показал Country до прогона, подтвердил обычные таблицы и Hide NA Off, затем запустил матрицу кнопкой. Надпись о готовности в панели мода не была видна, поэтому состояние `prepared` было прочитано из локального агрегата и сверено с активным процессом до разрешения нажатия. После проверки штатных таблиц владелец нажал Recheck и штатно закрыл игру. Временные артефакты были ограничены `IPA/Pending/Plugins/BoardX.SSCountryPivotResearch.dll`, затем `Plugins/BoardX.SSCountryPivotResearch.dll`, и выделенным `UserData/BoardX.SSCountryPivotResearch/`. Публичный итог сохраняет только обезличенные поля, времена и размеры.

## Решение для будущей навигации

| Наблюдение | GET для определения позиции | GET обычного целевого блока при cache hit / miss |
|---|---:|---:|
| You уже в совместимом обычном блоке или известен свежий ordinal | 0 | 0 / 1 |
| Один pivot даёт подтверждённый ordinary ordinal или страницу, окно не выровнено | 1 по нажатию | 0 / 1 |
| Pivot выдаёт пригодный aligned block с достаточными metadata и контрактом для `limit=100` | 1 | 0 / 0 при применимости блока |
| Pivot не даёт точной позиции или результат Inconclusive | Точный переход доступен с уже известным ordinal | 0 / 1, если позиция известна |

Числа относятся к готовой auth-сессии. Отдельно учитываются exchange, независимые метаданные, secondary enrichment и штатный трафик модов. **Для текущего Country Around You использовать вариант с известным совместимым ordinal.** При неизвестной позиции проверенный pivot не даёт точного перехода. Новая матрица сейчас не нужна для этого решения. Если потребуется отдельно подтвердить перенос на штатный размер, следующий различающий тест — сопоставление pivot и обычной выдачи при You за пределами первой сотни. В этом сеансе такой тест не запускался.
