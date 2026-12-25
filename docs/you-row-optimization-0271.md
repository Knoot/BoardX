# BoardX 0.27.1 — You Row Request Optimization

BoardX публикует обычную таблицу, затем выбирает источник You из обычных строк и совместимых блоков, свежего публичного Personal cache, пригодного результата из ответа и штатного Personal. Дополнительный результат хранится отдельно от строк таблицы и их индекса и проверяется при использовании. Сохраняются размеры 100/10, TTL 2 минуты, Legacy SS Friends с размером 12, источники secondary PP/AP и точное совпадение Player ID и Score ID для подсветки.

## ScoreSaber

- Уже готовая Steam-сессия допускает один защищённый hash scores GET для Standard Global или Country, если свежие метаданные активного realm из существующей загрузки подтверждают realm 1. Маршрут сохраняет page, limit и score-desc. Country передаёт тот же явный код страны. При отсутствии свежих метаданных, неподдерживаемом режиме или неподходящем владельце используется публичный GET. Пригодность проверяется по текущему кешу без ожидания метаданных или входа. [Проверенные маршруты](research/ss-api-research.md).
- Транспорт использует HTTPS ScoreSaber без redirects и cookies, общий score gate и cooldown. Guarded viewer-read остаётся отдельной операцией прежнего контракта. Для combined-загрузки `data` и `metadata` проходят обычный разбор, а необязательный `playerScore` разбирается отдельно. Неполный или отсутствующий объект оставляет обычные строки доступными. Нарушение identity кандидата прекращает использование сессии, сохраняя пригодные ordinary rows.
- Первый complete candidate остаётся в RAM и требует независимого совпадения точного владельца, карты, контекста и realm, Score ID и modified score. Эталон берётся из отдельного публичного блока того же scope или из публичного Personal той же карты и realm. Для Country дополнительно совпадает код страны. Штатный Personal обслуживает текущий You и может подтвердить сессию для следующих загрузок. `data` того же ответа не подтверждает `playerScore`. При конфликте счёта candidate отклоняется. Смена владельца, поколения или menu lease прекращает использование старой приватной части.
- Сохраняется raw Global rank. В Country позиция выводится только из подтверждённой строки scope. Неизвестный scope rank остаётся неизвестным. Исследования подтвердили поля SS accuracy, PP, даты, модификаторов, FC, replay, device, base score, combo и ошибок для использованных карт. Совместимость Country вне текущих 100 в BoardX 0.27.1 проверяется в игре.

## BeatLeader

- Country и Following сохраняют существующий `player` и фильтр. Для Global сервер читает `player.ProfileSettings.ShowBots`, поэтому BoardX передаёт владельца только при уже доступном публичном профиле с точным `showBots=false`. Позднее появление ID или профиля не инвалидирует совместимый Global block. [Сохранённая ревизия контроллера](https://github.com/BeatLeader/beatleader-server/blob/1474312940511b2810f403649cae80a15684baac/Controllers/ScoreController.cs).
- Код проекции General selection включает ID владельца и счёта, base/modified score, accuracy, PP и `withPp`, rank, replay, modifiers, FC, ошибки, комбо, timestamps, HMD/controller и часть профиля. В сохранённом контроллере проекция не заполняет Level и XP, а профиль DTO может сериализовать их как нули. В архивном публичном ответе Personal эти значения заполнены. Такая `selection` остаётся непригодной для замены Personal. Полный синтетический ответ проверяет ветку оптимизации, а достаточность актуального ответа BL остаётся предметом игровой приёмки. Уровень и XP из публичного Personal не подменяются значениями по умолчанию.
- Scoped `selection.rank` не используется как ordinal из-за равных результатов и обработки ботов. Scope rank остаётся известным только по обычной выборке. Global использует rank результата General.

## Бюджет primary scores и You

| Сценарий | GET |
| --- | --- |
| Совместимый кеш или смена visual page в том же блоке с пригодным You | 0 |
| Холодный блок, You уже в обычных строках или пригодном кеше | 1 |
| Холодный блок, пригодный SS `playerScore` или BL `selection`, You вне блока и кеша | 1 |
| Необходимый Personal при неподтверждённом SS или недостаточном ответе | До 2 |
| Ошибка combined-чтения с непригодной обычной частью | Попытка combined, до одного публичного ordinary и до одного Personal |
| HTTP 429 с действующим cooldown | Один отклонённый запрос, дальнейшие GET подавляются |

В журнале Schema 5 `http` различает `ssCombinedScores`, `primaryBlock`, `primaryPersonal` и отдельные `ssGameAuth` и `ssGuardedScores`. `youCandidate` фиксирует готовность, карантин, отказ и использование. События `cache` различают переиспользование блока или Personal. Метаданные, secondary и запросы других модов учитываются отдельно от бюджета. Диагностика содержит тип операции и результат без содержимого сессии или ответа. Настройки и форматы сохранённых данных совместимы с 0.27.0.

## Офлайн-проверка

**Offline Ready.** На каждой цели прошли 883 из 883 офлайн-тестов, включая 41 сценарий оптимизации. Семь explicit live-тестов оставлены для игрового допуска. Release 1.40.8 собран с 0 предупреждений, 1.44.1 — с четырьмя прежними предупреждениями CS0618. ZIP проверены по составу, SHA256 входящих файлов, версиям обеих DLL и встроенному manifest.

| Steam PCVR | ZIP в `.local/packages` | SHA256 |
| --- | --- | --- |
| 1.40.8 | `BoardX-0.27.1-1.40.8.zip` | `A4BFC80AC25F90390346AE40A7CDE9536065D6FC5AC10E5677B5A9DFEA819F20` |
| 1.44.1 | `BoardX-0.27.1-1.44.1.zip` | `B47874AD54B3056C5A90D98CA26B05447EBD8B741FC2598204D6A97272E7BC94` |

Корни сборки и будущей установки — `X:\BSManager\BSInstances\1.40.8` и `X:\BSManager\BSInstances\1.44.1`. Ожидаемые назначения — `IPA/Pending/Plugins/BoardX.dll` и `IPA/Pending/Libs/BoardX.Core.dll` в соответствующем корне. Установленные DLL 0.27.0 совпадают со своими SHA256 до сборки. В обеих очередях BoardX отсутствует. База рабочего дерева — `bd2fbfe`, изменения 0.27.1 локальные.

## Игровая приёмка

После подтверждения владельцем установить ZIP на обе Steam PCVR установки. Запуск, staging и live-запросы относятся к этой фазе.

1. На каждой версии проверить штатный старт BL/SS и доступность оригинальных таблиц, затем SS Global на Gee Hard / Standard. Если обычный Personal нужен для первого подтверждения, зафиксировать combined + Personal. На следующем естественном холодном блоке с You вне блока и кеша проверить 1 combined и 0 Personal. При естественном Soft Restart сверить повторное использование сессии.
2. Проверить SS Country на WAKE UP Expert+ / Standard (`cbcf)). Сначала проверить строку владельца в таблице и переключение visual pages внутри блока. Для сравнения 2 → 1 нужен отдельный естественный холодный блок с You вне данных и кеша. Исторический Global rank 768 не является позицией Country. Legacy SS Friends проверить обычным открытием с действующим фильтром и Hide NA.
3. Проверить BL Global, Country и Following с результатом владельца. Для пригодной `selection` вне холодного блока проверить один ordinary GET и отсутствие Personal. Если полей недостаточно, зафиксировать штатный Personal и причину. Не отправлять сравнительный запрос только ради проверки.
4. Сверить You, подсветку, Score Details, My Replay, secondary, Provider Menu и один Shadow/Handoff на каждой версии. Сохранить отдельный счёт ordinary, combined, Personal, cache, proof, POST, metadata и secondary с причиной fallback.

| Steam PCVR | SS Global | SS Country | SS Legacy Friends | BL Global | BL Country | BL Following | UI, auth и Soft Restart |
| --- | --- | --- | --- | --- | --- | --- | --- |
| 1.40.8 / BoardX 0.27.1 | Pass: cold после Soft Restart, 1 combined / 0 Personal, candidate accepted | Pass: 1 combined / 0 Personal, You в data | Pass: 1 Legacy GET, позиция You подтверждена | Pass: 1 ordinary + 1 Personal при неполной selection | Pass: 1 ordinary, You в data | Pass: 1 ordinary, You в data | SS login и Soft Restart Pass. Доступность My Replay подтверждена, выход из запущенного реплея потребовал перезапуска игры |
| 1.44.1 / BoardX 0.27.1 | Pass: cold после второго Soft Restart, 1 combined / 0 Personal, candidate accepted. Страницы 9–10 без новых primary GET | Pass: 1 public ordinary / 0 Personal, You в data | Pass: 1 Legacy GET, позиция You подтверждена | Pass: 1 ordinary + 1 Personal | Pass: 1 ordinary, You в data | Pass: 1 ordinary, You в data | SS login и reuse после обоих Soft Restart Pass |

На каждой версии первоначальный вход SS использовал один proof и один POST за проверенный процесс. Soft Restart сохранил сеанс без нового proof и POST. На 1.44.1 первый combined Global подтвердил владельца через штатный Personal, а после отдельного перезапуска игры это подтвердилось снова при переходе из Friends в Global. Метаданные и secondary фиксировались отдельно от счётчиков ordinary и Personal.

На 1.44.1 владелец подтвердил возврат из меню ScoreSaber с сохранением Gee, Global и номера страницы. Not Tested остаются экономия для SS Country с You вне блока, пригодная полная BL selection в боевом ответе, полная визуальная регрессия Score Details и Shadow/Handoff на обеих версиях и остальные сценарии Provider Menu. Воспроизведение BL-реплея стартовало, но причина невозможности выйти из него не установлена. Игровые проверки остановлены по указанию владельца. Финальный GO ожидает решения по остаточным ограничениям.
