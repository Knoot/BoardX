# Image System в BoardX 0.19.0

Для 0.19.1 см. [аудит и инструмент игровой приёмки](image-validation.md).

Подсистема принадлежит поколению меню. Запрос `ImageService.AcquireAsync(ImageKey, CancellationToken)` принимает точную идентичность источника, строку HTTPS URL и необязательную ревизию. Успех возвращает `ImageLease` со статикой, анимацией или первым кадром. Ошибки типизированы, отмена завершает задачу как отменённую. Внутри поколения запросы с одинаковым ключом делят один ресурс. Каждый потребитель отменяется и освобождает lease независимо. Для отображения передать lease в `ImageBinding.Bind` на HMUI ImageView с материалом BoardX. Привязка владеет lease, а подготовленный lease можно держать без привязки.

## Поставка и настройки

В BoardX.dll встроены SkiaSharp 4.159.0 для .NET Standard 2.1, Win x64 native DLL, адаптер декодера, SHA‑256 и лицензии. Mono.Cecil 0.11.6 используется только при сборке. Managed identity `BoardX.Images.Private.SkiaSharp`, имя native `BoardX_Images_Skia_4_159_0.dll`. Абсолютная загрузка из `UserData/BoardX/ImageDependencies/4.159.0/<hash>` проверяет SHA‑256, фактический путь и версию. SkiaSharp и worker загружаются из bytes. Привязка переиспользуется процессом, отдельный Unsafe в архив не включается.

Mod Settings → BoardX применяются кнопкой OK и штатным Soft Restart BSML. По IL обеих версий `Ok()` рассылает `apply`, затем вызывает `MenuTransitionsHelper.RestartGame`. Enabled, Shadow Mode, Context Handoff, Profile latency research и Image System читаются из неизменяемого снимка текущего меню. Действия с диагностическими файлами и Table Settings применяются сразу. По умолчанию анимация включена, 96 px, 15 FPS, 8 МиБ на GIF, 32 МиБ на кеш. Недопустимые значения нормализуются, GIF-бюджет ограничен общим кешем.

## Работа и бюджеты

До четырёх UnityWebRequest, FIFO среди доступных задач, 15 секунд на попытку с цепочкой перенаправлений, до трёх HTTPS-переходов. URL со встроенными credentials отклоняются. Лимит тела 4 МиБ контролируется по заголовку и фактически полученным байтам. Один primary buffer 4 МиБ, scratch 64 КиБ на слот и общий пул до 1 МиБ с шагом 64 КиБ. При нехватке secondary pool запрос один раз становится primary-only. Нативный worker держит primary до конца операции. По модели исследования Working RAM = max(16 МиБ, 2 × GIF limit), secondary pool при минимальном бюджете и 128 px составляет 128 КиБ. Это расчёт известных буферов, а не измерение footprint процесса.

Inspector ограничивает PNG/JPEG/GIF по содержимому, входу 4 МиБ, 1024 × 1024, 512 GIF-кадрам и 30 секундам нормализованного цикла; APNG и WebP отклоняются. Один worker использует SKCodec с RequiredFrame и RestorePrevious, до двух исходных bitmap для анимации и один для первого кадра или статики. Прямая растеризация в переиспользуемый page buffer с передачей до ACK: RGBA32, sRGB, straight alpha, строки Unity, вписывание без увеличения. Атлас 5 × 5 с gutter 2 px и extrude, включая полную последнюю страницу. Один Sprite на страницу. HMUI mesh modifier меняет только x/y UV0.

Успех без TTL, до 128 отрицательных ответов HTTP 404 с TTL 60 секунд. Учёт Resident + Reserved + Retired, старейший unpinned вытесняется первым. Retired учитывается до наблюдаемого уничтожения. Если анимация не помещается после освобождения, готовится первый кадр того же разрешения. Только статика использует резерв до 1,5× общего лимита. Один таймлайн на ресурс, продвижение только при активной привязке. Начало перехода из меню отменяет HTTP, закрывает worker entry/upload/commit и останавливает таймлайн. Уже начатый нативный вызов завершается асинхронно. Кеш сохраняется между gameplay и меню. Soft Restart завершает поколение и сохраняет учёт неуничтоженных Unity-объектов до следующего меню.

## Приёмка и открытые ограничения

Автономный Windows x64 smoke-тест обоих собранных payload проверил private-first и foreign-first со SkiaSharp 4.158.0. Извлечённые PNG, JPEG и GIF дали SHA‑256 пикселей из контрольного ImageProbe. Это проверка production bootstrap и декодера вне Unity. Показатели FPS, latency, RAM и VRAM production в игре не измерялись.

Прошли 448 офлайн-тестов, включая 12 новых сценариев настроек, модели RAM, буферов, структур изображений и выбора кадров. Обе Release-сборки и архивы проверены. Автоматизированная матрица Unity для кеша и leases, late join, upload/ACK, ошибок worker, отложенного уничтожения, поколения и lifecycle пока не выполнена.

UnityWebRequest сам управляет cookies. BoardX не добавляет токены, auth-заголовки или cookies и не очищает глобальный cookie cache. Гарантия отсутствия cookies движка для произвольного URL остаётся открытой. [Документация Unity SetRequestHeader](https://docs.unity3d.com/ScriptReference/Networking.UnityWebRequest.SetRequestHeader.html)

Для ручной приёмки на обеих версиях передайте игре аргумент `--boardx-image-diagnostics`, поместите в `UserData/BoardX/image-test-urls.txt` две строки с разрешёнными публичными HTTPS URL для статики и GIF, откройте **Mod Settings → BoardX → Image Diagnostics**. Показ создаёт по две привязки каждого источника. Проверить кривизну, clipping, совместную анимацию, закрытие, повторное открытие, gameplay, replay и OK → Soft Restart. Затем проверить изоляцию обеих версий SkiaSharp в Unity, сетевые ошибки и повтор primary-only, отмену и долгий churn. В игровом логе результаты загрузки обозначены PASS/FAIL/SKIP. Долгий прогон и фактические BL/SS CDN запросы остаются открытыми. Скоростные замеры ImageProbe не являются замерами BoardX.

## Контракт Avatar System 0.20.0

Интеграция этого контракта описана в [Avatar System](avatar-system.md).

Normal запрашивает изображения по мере необходимости. Shadow с Context Handoff On готовит ресурсы без активных привязок для текущего визуального диапазона, с Handoff Off подготовка отсутствует. Потребитель отменяет свои запросы при уходе из контекста. Совместимые подготовленные lease можно передавать в Normal. Для Player Profile источник Avatar, Name и Country будет выбираться в порядке активный Primary → второй провайдер. Потребители таблицы, You, Player Profile и Score Details подключены в 0.20.0.
