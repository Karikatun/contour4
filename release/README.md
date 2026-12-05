# Сборка «Контура-4» 0.3.57

Карта рассчитана на R.E.P.O. 0.5.4, Steam build 26893562. Откройте PowerShell 7 в корне репозитория. Понадобятся .NET SDK 10.0.404, библиотеки установленной игры, BepInExPack 5.4.2305, REPOLib 4.5.1 и установочный ZIP Contour4Valuables 0.2.7. Точные имена файлов и SHA-256 закреплены в [input-lock.json](input-lock.json).

## Собрать установочный ZIP

В рабочей папке проекта зависимость хранится по пути `contour4-valuables/dist/Contour4Valuables-0.2.7.zip`. Укажите путь к своей копии пакета. SHA-256 проверяемого ZIP `BB0982F690E20B81405E8CC0D90D7FA4367140C5C6D5499031B6994607046BFC`.

~~~powershell
./release/Build-Local.ps1 `
    -GameManaged '<путь к REPO_Data/Managed>' `
    -BepInExCore '<путь к BepInEx/core>' `
    -RepoLibPath '<путь к REPOLib.dll>' `
    -ValuablesPackage '<путь к Contour4Valuables-0.2.7.zip>' `
    -Output ./build/contour4-0.3.57
~~~

Скрипт проверяет закреплённые зависимости, четыре бандла из `release/bundles` и `contour4-l03.roompack`, собирает обе DLL и сверяет состав пары пакетов. В новом каталоге вывода появятся `Contour4-0.3.57.zip`, `build-inputs.json`, `build.log` и `package-pair.json`. Для сравнения сборок используйте SHA-256 записей из `package-pair.json`. Время записей может менять хеш целого ZIP. При наличии исходного пакета 0.3.56 его можно передать через `-Predecessor` для извлечения тех же четырёх бандлов.

## Экспортировать Л-03 V109

Используйте Blender 4.5.14. Исходная сцена, FBX, таблица материалов, текстуры и данные размещения находятся в [каталоге Л-03](../prototype/room-concepts/l03-rebuild-v109). Экспорт создаёт roompack, каталог C# и квитанцию в новом каталоге. Проверка повторно читает сцену и готовый roompack, сопоставляет коллайдеры, сетки и точки добычи.

~~~powershell
$blender = '<путь к Blender 4.5.14>'
$scene = './prototype/room-concepts/l03-rebuild-v109/L03.blend'
$out = './build/l03-export'
& $blender --background --factory-startup --disable-autoexec $scene --python-exit-code 1 `
    --python ./prototype/ring/Authoring/Build-L03V109Roompack.py -- --output $out
& $blender --background --factory-startup --disable-autoexec $scene --python-exit-code 1 `
    --python ./prototype/ring/Authoring/Verify-L03V109Roompack.py -- $out
~~~

Для воспроизведения 0.3.57 сборка берёт закреплённый [roompack](contour4-l03.roompack). При контрольном экспорте Blender повторил байты каталога и всех записей roompack, кроме младших разрядов координат в `meshes.bin`. Офлайн-проверку прошли 739 сеток, 84 148 треугольников, 119 коллайдеров и 47 точек опоры для добычи. Игровая проверка с хостом и гостем остаётся отдельным этапом.

## Редактировать Unity-ассеты комнат

Общие исходники комнат, материалы и все Unity `.meta` находятся в [release/room-authoring/Assets/Contour4](room-authoring/Assets/Contour4). Проект сборки бандлов открывается в Unity 6000.3.17f1. Три сценария процедурной разработки берут общие ассеты из этого же каталога и в подготовленной копии подставляют [12 процедурных вариантов префабов](../prototype/procedural/NativeRaid/PrefabOverrides/PreparedModules). Сами варианты лежат вне `Assets` и используют общие `.meta`, поэтому GUID и пути импорта сохраняются. `SharedInstituteStyle` используется проектом сборки бандлов.

Вносите правки в общий каталог при изменении общих ассетов. Для варианта, который меняется только в процедурном стенде, обновите соответствующий `.prefab` в `PrefabOverrides`. Запускайте подготовку в новом каталоге для проверки правок. `Build-PreparedModules.ps1` повторно использует `PreparedModules` в уже подготовленном проекте.

Путь `NativeRaid/Authored/Assets/Contour4` в заметках, включённых в установочный ZIP 0.3.57, относится к прежней структуре.

Для проверки изменений подготовки каталогов используйте новую временную папку. Эти команды выполняют копирование ассетов и заканчиваются перед запуском Unity.

~~~powershell
./prototype/ring/Prepare-RoomsUnity.ps1 -Project "$scratch/Rooms"
./prototype/procedural/NativeRaid/Build-PreparedModules.ps1 -Output "$scratch/Modules" -StageOnly
./prototype/procedural/NativeRaid/Test-PreparedRaidIntegration.ps1 -Output "$scratch/Integration" -PrepareOnly
~~~

Сравните относительные пути и SHA-256 файлов внутри `Assets/Contour4`, включая `.meta`, со снимком из [6c889e4](https://github.com/Karikatun/contour4/tree/6c889e40a3535e05702d4992ddbeda84dcf53ba5/prototype/procedural/NativeRaid/Authored/Assets). Для `Rooms` и `Integration` ожидаются `Rooms` и `PreparedModules` целиком. Для `Modules` ожидается только `PreparedModules`. Родительский `Assets/Contour4.meta` должен совпадать в `Rooms` и `Modules`. Интеграционный стенд оставляет его создание редактору Unity. Пути `Assets` находятся в `Rooms`, `Modules/Unity` и `Integration/Unity` соответственно.

## Историческая инструкция для 0.3.9

Команды и замеры ниже относятся к [дереву 0.3.9](https://github.com/Karikatun/contour4/tree/08da17f4b0326756a499a4c2a63c144dc28924df).

Для сборки распакуйте архив исходников и откройте PowerShell 7 в его корне. Используйте .NET SDK 10.0.404 и локальные зависимости из R.E.P.O. 0.5.2, BepInExPack 5.4.2305, REPOLib 4.5.1 и Contour4Valuables 0.2.4. Контрольные суммы зависимостей и ресурсов перечислены в release/input-lock.json.

## Собрать локальный ZIP

Укажите пути к каталогу REPO_Data/Managed версии 0.5.2, к BepInEx/core, к REPOLib.dll и к Contour4Valuables.dll. Последняя DLL находится в игровом ZIP отдельного мода. Для сборки используются точные AssetBundle из release/bundles.

~~~powershell
$root = (Get-Location).Path
$managed = '<REPO_Data/Managed из R.E.P.O. 0.5.2>'
$bep = '<BepInEx/core из BepInExPack 5.4.2305>'
$repoLib = '<REPOLib.dll из REPOLib 4.5.1>'
$valuables = '<Contour4Valuables.dll из Contour4Valuables 0.2.4>'
$assembly = './build/Contour4.dll'
$bundles = './release/bundles'
$project = './prototype/ring/Plugin/Contour4.csproj'
$revision = (Get-Content ./release/input-lock.json -Raw | ConvertFrom-Json).sourceRevisionId
dotnet build $project -t:Rebuild -c Release -o ./build "-p:GameManaged=$managed" "-p:BepInExCore=$bep" "-p:RepoLibPath=$repoLib" "-p:Contour4ValuablesPath=$valuables" "-p:PathMap=$root=/_/contour4" "-p:SourceRevisionId=$revision" "-p:DebugType=None"
./prototype/ring/Pack.ps1 -Bundle "$bundles/contour4-ring.bundle" -LoadingBundle "$bundles/contour4-loading.bundle" -RoomsBundle "$bundles/contour4-rooms.bundle" -PreparedModulesBundle "$bundles/contour4-prepared-modules.bundle" -TrenchBundle "$bundles/contour4-maintenance-trench.bundle" -Plugin $assembly -Output ./build/Contour4-0.3.9.zip
~~~

Перед сборкой сверьте хеш `REPOLib.dll` с `localReferences` в `release/input-lock.json`: игровая копия после перенаправления имеет тот же MVID, но другие байты и не подходит как исходная зависимость. Для воспроизведения сравните SHA‑256 записей архива по Test-PackagePair.ps1. `SourceRevisionId` воспроизводит метку базовой ревизии в метаданных обеих DLL при сборке из распакованного ZIP. SHA‑256 целого ZIP зависит также от метаданных архива, включая время записей. Для 0.3.9 эта метка указывает на базовый коммит `275863da44abf6de68eeeb70f0b8933956cea4f1`; изменения кандидата содержатся в ZIP исходников и не обозначают отдельный коммит.

Для проверки новых маршрутов запустите `prototype/ring/Test-PreparedPackage.ps1 -MapPackage <архив карты> -Output <новый каталог> -ExtractionBridges`. Проверка загружает бандлы из указанного ZIP и собирает рейды на трёх seed при 1, 4, 5, 8, 9 и 14 пройденных уровнях. Она проверяет ширину и непрерывность пути для ручного груза, провал и ориентацию подхода к штатной рампе. Для оценки масштаба снимите обычную камеру над серединой настила и широкий ракурс, где видны обе границы настила и шахта. В отдельной копии 0.5.2 пройдите мост в обе стороны с ручной ценностью. Замер рампы и входной площадки дополняется замером самого узкого участка.

Для проверки поворотной кабины подготовьте отдельный проект командой `prototype/procedural/NativeRaid/Test-NativeRaid.ps1 -Output <новый каталог> -PrepareOnly`. Откройте вложенный проект `Unity` в редакторе 6000.3.17f1 с параметрами `-batchmode -nographics -quit -executeMethod Contour4.NativeRaid.Editor.RaidQuotaRotaryChecks.Run`. В журнале ищите `CONTOUR4 ROTARY QUOTA PASSED`. Стенд проверяет стыковку, вызов с обеих площадок, возврат и восстановление после потери контроллера. В этом же проекте `Contour4.NativeRaid.Editor.RaidRotaryRuinsChecks.Run` проверяет свободный объём шахты, уклоны и стыки опор. Видимость, штатный ввод и сдачу груза проверяют в отдельной копии R.E.P.O. на seed −31, −30 и −29.

Отделку ближней площадки проверяйте в одиночном рейсе на seed −31 после первого уровня. Сравните входной кадр при том же FOV с базовым и сделайте боковой кадр при штатном свете. Для каждого укрытия проверьте проход с удержанием приседания в обе стороны и линии обзора с соответствующего конца пандуса.

При добавлении плоской секции стены проверяйте блок свойств каждого рендера в игре. После `Projection.Flat` расстояние вдоль стены лежит в координате `p.x`, даже если в комнате стена тянется по оси Z. Для такой проекции профиль должен выбирать `p.xy`. У накладок вокруг кольца одна ссылка на материал `Contour-4 painted plaster dado` оставляла блок проекции пустым. Сверяйте карту `_WearMap`, локальный кадр, `_WallAcross` и `_WearProfile.w` на фасаде и на его накладках, затем снимайте их штатной камерой. [Наблюдения по версии 0.3.3](../build/evidence/rotary-lift-033-native/REPORT.md)

## Пересобрать ассеты

Проекты Unity используются в редакторе 6000.3.17f1 (cf0352b38e81). Работайте с отдельной распакованной копией каждого проекта.

Проект release/room-authoring содержит оформленные префабы и исходники процедурного декора, включая восемь вариантов сферической камеры. Для пересборки двух бандлов выполните по очереди BuildRoomPrefabs.Build и BuildRoomPrefabs.BuildPrepared. Первый метод добавляет шейдер износа и три карты Poly Haven из папки Materials/SurfaceTextures. Их лицензии, авторы и контрольные суммы перечислены в [surface-textures.json](surface-textures.json). Чтобы заново сгенерировать сферические префабы из каталога, запустите `prototype/procedural/NativeRaid/Build-PreparedModules.ps1` с параметром `-Module spherical-chamber-variants` и отдельным каталогом вывода. Для зала Мёбиуса используйте `-Module mobius-hall`. Его перила входят в каталог коллизий. Переносите сгенерированные ассеты вместе с их `.meta`.

Для пересборки только ремонтной траншеи запустите `BuildRoomPrefabs.BuildMaintenanceTrench` в проекте `release/room-authoring`. Метод проверяет префаб, оба JSON-файла и зависимости. Пакет берёт траншею из `contour4-maintenance-trench.bundle`, а остальные подготовленные комнаты из исходного `contour4-prepared-modules.bundle`. Проверка `Test-PreparedPackage.ps1 -TrenchReplay` загружает оба бандла из ZIP.

См. release/ring-authoring/README.md для сборки кольца V10. Оригинальные данные установленной игры и зависимости используются только через локальные ссылки. В этом архиве сохранены исходники проекта, ресурсы уровня и бандлы для точной повторной упаковки.

Для узкой проверки точной размещённой сцены в изолированном Unity-проекте используйте SpaceJourney.PreparedModulePackageChecks.RunMobiusSmoke (пять пройденных уровней, seed -32). RunMobiusOutletWitnesses проверяет естественную раскладку с парным потолочным выходом и отдельную ограниченную проверку недоступного партнёра штатным подбором пары и размещением заглушки; Run выполняет полный набор раскладок. Переменные CONTOUR4_ROOMS_BUNDLE, CONTOUR4_PREPARED_BUNDLE и CONTOUR4_TRENCH_BUNDLE должны указывать на бандлы из проверяемого игрового ZIP.

Скрипт `release/tests/Verify-RoomSurfaceWear.ps1 -Baseline <Contour4-0.2.37.zip> -Candidate <Contour4-0.2.38.zip> -Output <каталог>` загружает ассеты из обоих архивов в отдельный графический проект Unity. Он сохраняет парные кадры и сравнивает коллайдеры, свет и маркеры. В проверке стартовых зон собирается авторская геометрия дока и гаража с тестовыми заглушками игровых типов.

Скрипт `release/tests/Verify-RoomBloodTraces.ps1 -Baseline <Contour4-0.2.38.zip> -Candidate <Contour4-0.2.40.zip> -Output <каталог>` проверяет следы в двух естественных раскладках. Он сравнивает опоры, коллайдеры, свет и маркеры и сохраняет парные кадры с одинаковым проверочным фонарём. Маски следов генерируются кодом `RoomBloodTraces.cs` при загрузке сцены.

Скрипт `release/tests/Verify-BrokenEquipment.ps1 -Baseline <Contour4-0.2.40.zip> -BaselineSource <распакованные исходники 0.2.40> -Candidate <Contour4-0.2.41.zip> -Output <каталог>` сравнивает две версии сцены. Он проверяет глубину отверстий, прежние габариты и положение деталей после сдвига координат. Обе сцены сняты с одинаковым проверочным фонарём.

Скрипт `release/tests/Verify-ReadableMaterials.ps1 -Baseline <Contour4-0.2.42.zip> -BaselineSource <распакованные исходники 0.2.42> -Candidate <Contour4-0.2.43.zip> -Output <каталог>` сверяет два набора материалов и снимает шесть пар кадров с одинаковым авторским освещением. Проверка включает сферическую камеру. Фактура дерева и крупного заполнителя бетона создаётся шейдером. Три исходные карты Poly Haven перечислены в `surface-textures.json`.

Для сравнения 0.2.46 и 0.2.47 используйте этот же скрипт с ключом `-BothHaveMaterialFamilies` и архивами соответствующих версий. Он сравнит назначение материалов и снимет шесть пар кадров в одинаковом свете. В 0.2.47 снижена пятнистость материалов, а на бетоне используются более мелкие неровные зёрна.

В 0.2.48 добавлена проверка каждого слота материала в собранном каталоге и его запасном варианте. Запустите `release/tests/Verify-MaterialCoverage.ps1 -Package <архив карты> -Output <каталог> -EditionSource <распакованные исходники того же архива>` для обеих версий. `compare-coverage.py <база> <кандидат> <вывод>` сверит состав сцен, материалы и контрольные сигнатуры геометрии и света. Для проверки авторского стартового модуля Unity использует ту же фабрику моделей, отделённую от вызова, который ищет штатный фургон в запущенной игре.

Скрипт `release/tests/Verify-EquipmentLoot.ps1 -Baseline <Contour4-0.2.43.zip> -BaselineSource <распакованные исходники 0.2.43> -Candidate <Contour4-0.2.44.zip> -Output <каталог>` проверяет опору, габарит и свободный ход предмета в обеих нишах, отклонение неподходящих предметов и совпадение обычных точек, света и проверенных проходов. Геометрические пробники используют размеры штатных часов и кубка. Фактические предметы и штатный захват дополнительно проверяются в игре.

Для независимой проверки стен выполните release/tests/Invoke-WallCatalogAudit.ps1 для архивов .51 и .52, передав -Package, -EditionSource и -Output для каждой версии. Затем запустите compare-wall-catalog.py <вывод .51> <вывод .52> <сводка>; для кадров требуются Python Pillow и Segoe UI в Windows.

Для проверки парных укрытий используйте `release/tests/Verify-PairRacks.ps1 -SourceArchive <ZIP исходников> -Package <игровой ZIP> -Output <новый каталог>`. Скрипт проверяет подготовленные комнаты и запасную геометрию в изолированном Unity Editor; отчёт и входные хеши сохраняются в каталоге вывода. Для регрессий ранее проверенной мебели доступен `Verify-PreviousRegressions.ps1`.
