# Context Handoff

## ScoreSaber 3.5.7 и PPv3

27.12.2026 в обоих игровых логах BoardX 0.27.1 зарегистрировал `publication or hide contract unavailable`. В установленных ScoreSaber 3.5.7 (коммит `1a202f0b46def6d2086df80788ec0ead266fd91a`) отсутствует `LeaderboardPresentationController.ShowLoadedLeaderboard`. Это мешало подключению ещё до проверки realm.

| Beat Saber | SHA-256 ScoreSaber.dll |
|---|---|
| 1.40.8 | `A6D5A4AD15839D1161870C4BE82AA5607A1C4B8DE16C8726AC7672032DBEAF09` |
| 1.44.1 | `BEB0B50B6DAD0DF5657785A7F3B09840CBFD8FB177C788ACF9C6E4C973AD0C94` |

По IL обеих DLL `LeaderboardScreenSession.SetState` записывает `_state` перед событием. `LeaderboardScreenCoordinator.LeaderboardStateChanged(LeaderboardScreenState)` вызывает `ApplyState`. BoardX наблюдает этот метод и прежние DidActivate/DidDeactivate. Передача требует актуальной видимой таблицы, Loaded либо Empty, совпадения карты и scope, допустимой страницы и [контекста PPv3](api-contracts.md#scoresaber-ppv3). My Plays и Around Player не передаются. Loading не публикует новую цель. Для старого интерфейса оставлен путь ShowLoadedLeaderboard с тем же ограничением realm.

Если при явном выборе PPv3 нерейтинговая карта возвращает Default / Unranked, переносится только навигация без сравнения строк. Явный выбор Default в оригинальном SS не переключает BoardX на realm 1.

**Игровая проверка 27.12.2026.** Владелец подтвердил переходы из Global, Country и Friends в BoardX и отображение PPv3. На обеих версиях игры с BoardX 0.27.2 в логе есть `publication and hide hooks attached`. В журналах BoardX зафиксированы следующие переходы ScoreSaber со статусом `completed`.

| Beat Saber | Global → BoardX | Country → BoardX | Friends → BoardX |
|---|---|---|---|
| 1.40.8 | Страница 1 → 1 | Страница 1 → 1 дважды | Страница 1 → 1 |
| 1.44.1 | Страница 2 → 2 | Нет записи в этой сессии | Нет записи в этой сессии |

На 1.40.8 также отмечены один `partiallyReused` при смене провайдера, пять открытий без наблюдаемого контекста и четыре успешных ответа Friends HTTP 200. Хеши DLL в обеих установках соответствуют сборкам до изменения точности PP/AP. Проверка отображения сотых в игре остаётся открытой.

**Сценарии полной проверки.** Включить Auto, Shadow и Context Handoff. Дождаться загрузки SS PPv3, перейти из Global со страницы 2, Country и Friends в BoardX. Сравнить вкладку, страницу при совместимом Hide NA, PP и позицию You. Проверить возврат из My Plays, переключение на Default и обратно, повторный вход после Soft Restart. В логе ожидается `publication and hide hooks attached`. Сборка, проверка IL и тестовые вызовы наблюдателя не доказывают работу Harmony в игре.

## 0.21.4 — промежуточная таблица

В сессии 1.44.1 от 15.12.2026 11:10:14 зафиксированы 969 записей, два успешных SS Handoff и пять отказов. В трёх случаях активация SS между BL и BoardX сбросила BL Following/Country/Following за 161/143/167 мс до открытия BoardX. В 11:11:00.144 прогнозировался SS, в .146 BL скрылся, в .147 активация SS дала Invalidate, в .290 появился independent fallback. Актуальная SS публикация между этими событиями отсутствовала.

При переключении сохраняется одна запись предыдущей навигации до истечения исходной секунды Grace. Скрытие запускает отсчёт, а подтверждение промежуточной таблицы запускает его лишь при отсутствии сигнала скрытия. Повторы не продлевают срок. Новый актуальный контекст заменяет прежний, явно неподдерживаемый контекст сбрасывает его. Смена карты, владельца и выход из меню применяют существующие проверки. Проверка срока происходит также при открытии BoardX, независимо от таймера очистки. Это ограниченная эвристика, не доказательство намерения пользователя. Navigation/Data Handoff и сетевой бюджет сохранены. Событие retainedContextInherited подтверждает передачу после промежуточной активации.

Обе установленные LeaderboardCore 1.7.0 имеют одинаковый SHA256 C469FD12BA0376BFA84C02C73FE7D72A6A8D61EEF364EFE91B31FA24171B9C4C. Register/Unregister используют LeaderboardId как ключ словаря, OnLeaderboardsChanged передаёт Values, контроллер копирует список и фильтрует его через ShowForLevel. Проверенный путь регистрации не предоставляет публичного Priority/SortOrder для размещения BoardX между SS и BL. Состав и порядок регистрации других модов могут менять видимый список. Порядок и идентификаторы не изменены.

На 1.44.1 сначала проверить быстрые BL Global (по возможности Page 2), Country и Friends через SS, затем дождаться публикации каждого из трёх SS scopes перед открытием BoardX. Проверить истечение Grace и явный неподдерживаемый контекст. На 1.40.8 повторить шесть scopes, смешанные переходы и возврат в меню. На обеих версиях проверить Handoff Off/On, Soft Restart и выход из игры. Сверять наследование навигации и использование данных отдельно.

Тесты используют production ShadowHandoffTransition и LeaderboardSession с управляемым временем и смоделированными вызовами Unity. При подстановке сброса 0.21.3 четыре сценария воспроизводят independent fallback. Границы 999, 1000 и 1001 мс проверяются до выполнения отложенной очистки. Harmony/Unity и полный контур BoardLeaderboard остаются предметом игровой приёмки.


## 0.21.3 — восстановление BeatLeader Handoff

После запуска обеих Steam-версий и применения IPA Pending провести по одному короткому сеансу. При Primary Auto, Shadow Mode On и Context Handoff On открыть BL Global (желательно со страницы 2), Country и Friends и после каждого перейти в BoardX. Повторить для SS Global, Country и Friends. Затем проверить BL Friends → BoardX → SS Global → BoardX и SS Friends → BoardX → BL Country → BoardX. Выйти из выбора карты, вернуться и повторить один BL и один SS переход. Завершить проверкой Handoff Off/On, Soft Restart и выхода из игры. Страницы Friends проверять при наличии результатов.

Сверить `navigation/inherited` с provider, scope и страницей. Отдельно отметить `dataHandoff/reused`, `loaded` или `loadFailed`, независимый fallback и результат после возврата. При Primary Auto сохраняются BL Global → BL Global, BL Country → BL Country, BL Friends → BL Following и все три одноимённых SS scope.

### Диагностика 0.21.2 на 1.44.1

Игровой лог начат 15.12.2026 в 10:53:22. JSONL той же сессии содержит 3522 записи, семь завершённых SS Handoff (3 Global, 1 Country, 3 Friends) и 20 отказов `noObservedContext`. Успешных BL Handoff нет. По локальному времени в 10:54:35.687 BL Global Page 2 сравнил 10/10 строк, а в 10:54:36.777 BoardX зарегистрировал отсутствие контекста и independent fallback. Для BL Country и Friends подтверждены сравнения 7/7 и 4/4. Это локализует наблюдаемый дефект после принятия навигации и подготовки Shadow. Сеанс 0.21.2 на 1.40.8 в доступных JSONL отсутствует. В логе 1.44.1 прежний стек ImageService.Dispose не найден.

У обеих установок LeaderboardCore 1.7.0 с одинаковым SHA256 `C469FD12BA0376BFA84C02C73FE7D72A6A8D61EEF364EFE91B31FA24171B9C4C`. В IL LeftButtonClick и RightButtonClick(CustomLeaderboard) скрывают исходную таблицу, меняют currentIndex и вызывают Show для orderedCustomLeaderboards[currentIndex - 1]. Правая кнопка без аргументов вызывает перегрузку. Индекс 0 ведёт к UnYeetDefault. SwitchToIndex валидирует индекс, вызывает Hide и Show либо SwitchToDefault. OnLeaderboardLoaded и обновление списка могут выполнить дополнительные переходы. Show может отложить работу через WaitForScreen и вызвать Show повторно.

Подтверждён дефект правила из 0.21.2. Любой ранний callback с прогнозом отличного от BoardX destination, как и повторный Show исходного BL, удалял уже принятый контекст, очищал ожидающие события обоих observers и отменял Shadow. Более поздний Show BoardX уже не мог восстановить его. В 0.21.1 та же ветка только снимала отметку назначения. Старый JSONL не содержит трассы этих callbacks, поэтому конкретный вложенный вызов, запустивший сброс в каждой исторической попытке, установить по журналу нельзя.

В 0.21.3 прогнозы индекса сохраняют текущий контекст. Show подтверждает цель после активации ViewController, а выход к default подтверждается через UnYeetDefault. Повторный показ того же провайдера сохраняет навигацию. Подтверждённая смена цели инвалидирует старую навигацию и ожидающие события уходящего провайдера. Hide удерживает исходный контекст в прежнем окне одной секунды, повторный Hide срок не продлевает. Смена карты, меню и Dispose по-прежнему очищают состояние. Ожидающий BL callback проверяет видимость и тип таблицы перед принятием.

Регрессионные тесты используют production ShadowHandoffTransition и LeaderboardSession, а порядок вызовов Unity/Harmony моделируют. Четыре сценария (BL Global, Country и Friends с готовыми, активными, отсутствующими и просроченными данными) воспроизводят независимый fallback при восстановлении правила 0.21.2 и проверяют наследование scope/page после исправления. Ещё четыре теста проверяют инвалидирование при подтверждённой смене цели. Поведение SS OnEnable, pending publication, Country/Region, Hide NA и защита ImagePump сохранены. REST budget без изменений. Фактический порядок событий в игре подлежит приёмке на обеих версиях.

Прошли 573 офлайн-теста. Шесть explicit live API tests не запускались. Обе Release-сборки и состав ZIP проверены, манифесты указывают соответствующие игровые версии. В 1.44.1 остались четыре прежних предупреждения об устаревших API. Хеши обеих DLL в каждом IPA/Pending совпадают со сборкой 0.21.3. Активные Plugins/Libs на момент проверки содержат 0.21.1 для игры 1.40.8 и 0.21.2 для игры 1.44.1. Дублирующихся сборок BoardX в активных каталогах нет. Загрузка 0.21.3 игровым процессом ожидает ручного запуска.

## История 0.21.2

## Ручная приёмка: действия пользователя

Игра автоматически не запускается. После автоматизированных проверок и установки повторить один сеанс на **каждой** версии Steam (1.40.8, 1.44.1):

1. Primary Auto, Shadow Mode On, Context Handoff On. SS Global → BoardX, SS Friends → BoardX. Выйти из выбора карты и вернуться без смены карты. Повторить SS Global, Country, Friends → BoardX. Проверять provider/scope и страницу отдельно от переиспользования данных.
2. Проверить BL Global, Country, Friends → BoardX (Friends открывает BL Following). Для Global/Country выбрать страницу >1, если доступна. Многопагинные Friends проверять только при наличии результатов.
3. Несколько раз: BL Friends → BoardX → SS Global → BoardX; BL Global → BoardX → SS Country → BoardX; SS Friends → BoardX → BL Global → BoardX.
4. Проверить несовпадающий Hide NA оригинального SS и BoardX Friends, затем совпадающий. Настройки BoardX применять через OK → Soft Restart. Navigation должен сохранить SS Friends; несовместимая пагинация начинается с 1. Не нужны новые результаты или наличие NA. NF остаётся видимым.
5. Проверить Primary BL/SS: межпровайдерные Global/Country начинаются с 1; Following/Friends не преобразуются друг в друга. Затем Handoff Off/On, gameplay и replay с возвратом, Soft Restart, завершение игры. Проверить отсутствие повторных observers и ImageService.Dispose exception.

Для каждой попытки фиксировать Navigation Passed/Failed, Page Passed/Failed/Not Tested, Data reused/new load и восстановление после возврата. Normal-загрузка правильного контекста означает успешную навигацию, но не Data reuse. Ограничения Friends total>24/Hide NA проверять только при наличии соответствующего набора; отображение штатной недоступности допустимо.

## Доказательства и границы вывода

Анализировались установленные production DLL и существующие журналы **раздельно по game/session/utc**. UserData обеих установок является ссылкой на общий каталог: путь файла сам по себе не определяет версию игры. UTC JSONL сопоставляется с игровым логом со смещением +03:00.

**1.44.1:** сессия 15.12.2026 с запуском 10:15:03, JSONL 1429 записей, 7 completed и 13 rejected/noObservedContext. Последний принятый SS Friends — 10:16:06.819, очистка block caches — 10:16:11.625. В игровом логе выход из selection в 10:16:11, повторная активация в 10:16:17, SS Loaded в 10:16:18/50/54/59. BL продолжает работать. Независимый BL Following после rejected — fallback, а не передача старого BL.

Подтверждён дефект lifecycle: EndSelection обнуляет _detail, а MapSelectionObserver 0.21.1 восстанавливает его только из RefreshContent. IL StandardLevelDetailView.OnEnable в обеих играх не вызывает RefreshContent. Повторная активация неизменённого selection не восстанавливает условие CanObserve для SS; BL не требует _detail в своём входном callback. Regression с production MapSelectionObserver воспроизводит эту потерю на обработчике 0.21.1 и проходит после исправления. Это объясняет наблюдаемый отказ после возврата в 1.44.1. Старые журналы не записывали каждую ветку CanObserve; прямое значение _detail в момент каждой потерянной публикации не зафиксировано.

**1.40.8:** в четырёх содержательных сессиях 0.21.1 зафиксированы 19 rejected/noObservedContext (2+6+4+7), при продолжающихся SS Loaded. Совпадающий дефект OnEnable подтверждён DLL, но точная причина каждого отказа этой версии **не доказана**: нет снимков gating state. Связь с Hide NA также не доказана для всех отказов. Отдельно подтверждён дефект кода: несовпадение Hide NA раньше удаляло всю Friends navigation, Global Hide NA тоже отклонялся. Эти ветки исправлены независимо от гипотезы о сессии.

ScoreSaber SHA256:

| Игра | Plugins/ScoreSaber.dll |
| --- | --- |
| 1.40.8 | 3992353D7A71B3A8B13BDC63F6905F3CE6337F8FFF423352657A03D19A331BC7 |
| 1.44.1 | 05E024B7F025D813799A700BBBB8DCA305D43FC96B738BBA9FED1B82E1EF3D9B |

В обеих DLL LeaderboardScreenScope содержит Global=0, AroundPlayer=1, Friends=2, Country=3. Production сопоставляет **имена**, не числа. Проверены ShowLoadedLeaderboard, DidActivate/DidDeactivate, CurrentState, _beatmapKey, _scope, _page, RealmId, настройки Hide NA, locationFilterMode и GameSession.PlayerId/LocalPlayerInfo.playerId. Region сохраняет ограничение несовместимости, owner проверяется против локального Steam пользователя. LeaderboardQueryService.GetLeaderboardQuery задаёт Limit=10. Для Country не выводится страница из глобального rank и не применяется Global comparator.

Ошибка LeaderboardCore PanelView_SetIsLoaded связана с отсутствующим старым типом ScoreSaber.UI.Leaderboard.PanelView (см. environment.md). BoardX использует собственные hooks проверенных методов новых SS controller и LC navigation; первоначальные успешные SS Handoff доказывают, что эта ошибка сама по себе их не отключила. Связь с последующим отказом не установлена.

## Контракт

| Источник | Primary Auto | Страница при совместимой пагинации |
| --- | --- | --- |
| BL Global | BL Global | исходная |
| BL Country | BL Country | исходная, после проверки owner/country |
| BL Friends | BL Following | исходная, после проверки owner |
| SS Global | SS Global | исходная |
| SS Country | SS Country | исходная, после разрешения локального SS country |
| SS Friends | SS Friends | исходная visual page, после проверки membership/Hide NA |

Navigation Handoff устанавливает runtime provider/scope/page без зависимости от готовности Shadow page, comparator или TTL. Data Handoff отдельно использует существующую session и ключи совместимости, freshness и cancellation. Cache miss/expired TTL дают Normal-загрузку той же цели. Уменьшение total ограничивает страницу после ответа. Настройки PrimaryLeaderboard, SelectedScope, независимая страница и Hide NA не записываются при наследовании.

При Primary BL/SS сохраняется принудительный provider. Global/Country могут перейти между провайдерами с Page 1 и разрешением целевого owner/country. Социальные Following и Friends несовместимы: independent fallback с incompatibleSocialScope. Нет автоматического преобразования социальной выборки.

Hide NA Friends: Off/Off и On/On допускают совместимую пагинацию; Off/On и On/Off сохраняют SS Friends, используют настройку BoardX и Page 1. Global/Country оригинального SS с Hide NA наследуют provider/scope, но Page 1. Несовместимые original rows не используются для сравнения. Можно подготовить собственные данные целевого запроса Shadow, не меняя настройки оригинального мода. Membership change сбрасывает страницу, не provider/scope. Friends REST остаётся legacy по 12 с visual pages по 10; номер страницы оригинального v2 SS уже visual по 10 и не преобразуется в legacy page.

SS Country использует существующие LocalPlayerSource, PlayerProfileService, ScopeResolver и Country provider. Country берётся только из подтверждённого профиля локального SS owner; не из строк таблицы или прошлого BL country. Compatible Shadow/Data работает через общую production session. Comparator Country намеренно пропускается: эквивалентность строк и глобальных/scoped rank этим исправлением не заявляется.

Неразрешённая целевая страна/недоступные Friends показываются как недоступность цели. Independent fallback допустим при Handoff Off, неизвестной/устаревшей/чужой навигации либо несовместимой принудительной социальной выборке. Data miss/ошибка загрузки не являются основанием подменять SS на BL.

## Lifecycle и диагностика

OnEnable и RefreshContent восстанавливают selection; OnDisable очищает только текущую instance. SS публикация удерживается в текущем observer до событий активации selection/view/выхода из BoardX и проверяется синхронно по видимости, CurrentState, map/page, realm и фильтру. Однократного Task.Yield и произвольных задержек больше нет. Hide/EndSelection/смена original provider/Dispose удаляют pending publication. Переход к BoardX сохраняет прежнее bounded grace 1 секунда; смена original provider сразу инвалидирует предыдущую навигацию.

SS, BL и LC switch observers имеют единственного активного владельца статических hooks. Замена освобождает прежнего владельца до подключения; поздний Dispose старой instance не снимает hooks новой. Отложенные BL callbacks инвалидируются поколением selection; comparator callbacks сохраняют request/map/epoch guards. Pending выход из Normal принимается событием видимости, без гонки с единственным Yield. Scene exit/Soft Restart освобождают hooks и отменяют работу.

Добавлены observer/publicationSkipped с причинами selectionInactive, originalInactive, publicationSuperseded, selectionOrMapChanged, отсутствия comparator scores и ошибок reflection. Navigation inherited/partiallyInherited/independentFallback и dataHandoff reused/loaded/loadFailed позволяют различать перенос и загрузку. Не записываются имена, ID игроков, auth, friends filters или сырые строки. При новом отказе достаточно существующего JSONL и игрового лога конкретного сеанса; повторять старые переходы ради диагностики не требуется.

## Image cleanup

В 1.44.1 в 10:20:36 стек Behaviour.set_enabled → ImageService.SetMenu → Dispose указывает на уже уничтоженный **ImagePump**, единственный enabled setter этого метода. Он DontDestroyOnLoad, но Unity может уничтожить его раньше Zenject Dispose при выходе. Теперь проверяется Unity overloaded null перед enabled и доступом gameObject. Service снимается с живого pump, повторный Dispose остаётся безопасным. Отказ image cleanup изолирован в BoardLeaderboard: обязательная очистка observers, событий, отмены/session и остальных владельцев продолжается. Порядок и архитектура image jobs, worker drain и лимиты сохранены. Фактическое Unity destruction требует игровой проверки.

## Автоматизированная проверка

Production MapSelectionObserver/ScoreSaberObserver компилируются в тесты с минимальными runtime adapters. Проверяются повторный вход без RefreshContent, события активации, старое CurrentState, hide, disposed observer, чужой OnDisable и восстановление после unsupported scope/Hide NA. Тесты не запускают Harmony и не эмулируют Unity native destruction. Матрица шести scopes × трёх Primary modes проверяет выбор runtime provider/scope/page; социальное отклонение проверяет общий production CanTransferScope. Существующие тесты session проверяют in-flight/ready/TTL/cancellation, Friends — ранги, You, invalidation, membership, Hide NA/NF, страницы, лимиты запросов и приватность. Полная интеграционная игровая матрица остаётся открытой.

REST endpoints, TTL и limits не изменены. Нет polling, фоновых retries или загрузки всех Friends pages; исключение — существующий полный snapshot total≤24. Новая навигация сама сетевых запросов не делает. При несовместимых данных выполняется обычная необходимая загрузка целевого контекста.

Сохранено прежнее ограничение бюджета: SS Friends не запускает Shadow-загрузку при Context Handoff Off.

## Результаты поставки 0.21.2

- Полный офлайн-набор: **565 passed, 0 failed**. Шесть существующих explicit live API tests не запускались; игровой runtime не проверялся.
- Regression повторного открытия selection воспроизведён на обработчике MapSelectionObserver из базового коммита 73eeb6a; после добавления OnEnable проходит. Добавлена 41 проверка observer/Navigation contracts, включая шесть scopes × три режима Primary, Hide NA, v2/legacy страницы, owner, Region, comparator miss и поздний Dispose старого меню. Устаревшая проверка полного отказа при Hide NA mismatch заменена проверками нового контракта; Handoff Off остаётся покрыт BoardRunPolicy.
- Штатные Release-сборки и упаковка обеих целей успешны. 1.40.8: 0 ошибок/предупреждений; 1.44.1: 0 ошибок, 4 существующих obsolete API warnings (FindObjectOfType, CreateText, enableWordWrapping). Новых зависимостей нет. Сборка использовала локальный NuGet cache; онлайн NuGet audit недоступен в ограниченном окружении и отключён для этого запуска.
- Проверены встроенный manifest, gameVersion, AssemblyVersion 0.21.2.0 обеих DLL, SHA256, состав ZIP и IL Unity null guard в production ImageService.SetMenu. Архивы: `BoardX-0.21.2-1.40.8.zip`, `BoardX-0.21.2-1.44.1.zip`. В каждом только BoardX.dll, BoardX.Core.dll, notices и две лицензии.
- Обе цели размещены штатно в `IPA/Pending/Plugins/BoardX.dll` и `IPA/Pending/Libs/BoardX.Core.dll`; совпадение хешей с production artifacts проверено. Активные Plugins/Libs содержат 0.21.1 до следующего запуска BSIPA. Это отложенная установка, не подтверждение загрузки 0.21.2 игровым процессом. Конфликтующих assembly identities BoardX не обнаружено; оригинальные BL/SS не заменялись, исследовательские DLL не устанавливались.
- Открыты ручная матрица выше, реальная многопагинная Friends при наличии набора, Unity native destruction, Soft Restart и повторные переходы gameplay/replay. Для 1.40.8 точная ветка исторических отказов остаётся неподтверждённой; добавлена адресная диагностика. Полный offline orchestration BoardLeaderboard и настоящий Harmony/Unity не эмулируются тестовыми adapters. Игровая проблема не объявляется закрытой до приёмки.

## You Row и счётчик отправок в 0.27.1

Перед ready/reused Handoff проверяет совместимость контекста страницы и отдельно пригодность You. Возраст строки определяется её источником. Свежий блок может быть показан сразу, пока просроченный You разрешается штатным путём. `newHttp` отражает разность общего числа сделанных Normal `SendAsync`, включая `ssCombinedScores`. Передача уже отправленного запроса не увеличивает счётчик. Для привязки запроса к отдельному блоку служит `data.request`.
