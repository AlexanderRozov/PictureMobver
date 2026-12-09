# PictureMobver — Media Library: архитектура тегов и поиска дубликатов

**Статус:** проектное предложение  
**Область:** C#-приложение PictureMobver  
**Цель:** расширить существующий функционал каталогизацией изображений, локальными тегами, поиском и управлением дубликатами по образцу полезных возможностей Hydrus Network — без переноса Hydrus целиком.

---

## Текущее состояние реализации в PictureMobver

В рабочей ветке `feature/readable-architecture-skia`:

- `IMediaAssetRegistrar` находится в Core; `Infrastructure.Media.MediaAssetRegistrar` реализует этот порт и выполняет потоковое SHA-256/metadata hashing.
- `AssignTagsUseCase`, `RemoveTagsUseCase` и `SearchTagsUseCase` уже существуют в Application и используются Local Library; `GetOrCreateTagUseCase` добавлен как отдельная операция для сохранения существующего поведения фильтров.
- UI-обработчики тегов вынесены в `LocalLibraryTagController`; чтение назначений и гидратация результатов пока используют `ITagRepository` напрямую, без дублирования SQL или хранения данных в UI.
- Локальные и provider tags по-прежнему различаются через `TagOrigin`; импортированные теги отображаются только для чтения.
- Схема SQLite и миграции в рамках этого рефакторинга не менялись.

Этот раздел фиксирует текущее состояние кода, а не отменяет оставшиеся пункты целевой архитектуры.

---

## 1. Цели и границы

### 1.1. Цели

1. Добавить локальную систему тегов, независимую от конкретного сайта или провайдера.
2. Сохранять исходные теги провайдеров и их происхождение.
3. Поддержать нормализацию, псевдонимы (aliases), иерархию тегов и объединение тегов.
4. Реализовать поиск по сочетаниям тегов, исключениям и метаданным.
5. Развить существующий Duplicate Finder:
   - точные дубликаты по SHA-256;
   - визуально похожие изображения по pHash/dHash;
   - ручную проверку совпадений;
   - безопасное разрешение групп и связей.
6. Разделить логическую сущность изображения и физические файлы на диске.
7. Сохранить совместимость с существующей архитектурой и текущими сценариями загрузки.

### 1.2. Не входит в первую реализацию

- Полный перенос Hydrus Network.
- Автоматическое удаление файлов.
- Автоматическая генерация тегов нейросетью.
- Синхронизация между устройствами или серверная библиотека.
- Перемещение всех файлов в собственное хранилище приложения.
- Полная переработка Gallery Browser или широкое MVVM-переписывание.
- Изменения Rust-порта на этапе C#-реализации.
- Фоновое сканирование файловой системы через FileSystemWatcher.

### 1.3. Приоритеты проекта

1. Надёжность текущего C# download pipeline остаётся приоритетом.
2. Новая подсистема разрабатывается отдельно и не должна ломать `main`.
3. Не изменять Rust-порт до завершения и проверки C#-реализации.
4. Повторно использовать существующие Duplicate Finder и SQLite-компоненты после проверки их реального состояния.
5. Вносить изменения небольшими миграциями и use case за use case.

---

## 2. Архитектурные принципы

Целевая подсистема называется **Media Library** и состоит из двух взаимосвязанных частей:

- **Media Identity** — идентичность изображения, его хеши и физические расположения.
- **Tagging** — локальные и импортированные теги, их связи и поиск.

Ориентироваться на существующее разделение слоёв:

```text
Presentation (Avalonia UI)
        |
Application (use cases)
        |
Core (модели, контракты, правила)
        |
Infrastructure (SQLite, файловая система, декодеры)
```

Правила:

- Core не зависит от SQLite, Avalonia, HTTP и конкретных провайдеров.
- Application координирует сценарии через интерфейсы.
- Infrastructure реализует хранение и технические операции.
- UI не содержит SQL и не выполняет хеширование самостоятельно.
- Не переносить классы между проектами только ради соответствия целевой схеме: сначала проверить текущую структуру.
- Не создавать вторую SQLite-базу, если текущая база может безопасно принять новые таблицы и миграции.

---

## 3. Концептуальная модель

### 3.1. MediaAsset

`MediaAsset` — логическая идентичность конкретного набора байтов изображения.

Один `MediaAsset` может иметь несколько физических расположений. Например, один и тот же файл может находиться в двух каталогах, но регистрироваться как одна сущность по SHA-256.

Предварительная модель:

```csharp
namespace PictureMobver.Core.Media;

public sealed record MediaAsset(
    Guid Id,
    string Sha256,
    string? PixelHash,
    ulong? PHash,
    ulong? DHash,
    bool IsAnimated,
    int Width,
    int Height,
    string Format,
    long FileSize,
    DateTime CreatedAtUtc,
    DateTime LastVerifiedAtUtc);
```

Назначение полей:

| Поле | Назначение |
|---|---|
| `Id` | Внутренний стабильный идентификатор |
| `Sha256` | Идентификатор точного содержимого |
| `PixelHash` | Возможный будущий хеш нормализованных пикселей |
| `PHash` | Перцептивный хеш |
| `DHash` | Разностный хеш |
| `IsAnimated` | Признак анимации |
| `Width`, `Height` | Размеры изображения |
| `Format` | Формат файла |
| `FileSize` | Размер проверенной версии файла |
| `CreatedAtUtc` | Время регистрации в библиотеке |
| `LastVerifiedAtUtc` | Последняя проверка файла |

Важно:

- SHA-256 определяет точное совпадение байтов.
- pHash/dHash являются признаками визуального сходства, а не доказательством идентичности.
- `PixelHash` — резерв для будущего этапа, не обязательная часть первой реализации.
- Перекодированный файл с другими байтами — отдельный `MediaAsset`, даже если визуально он почти идентичен.
- Хеши должны вычисляться потоково, без загрузки всего оригинала в `byte[]`.

### 3.2. MediaLocation

`MediaLocation` описывает физическое расположение файла.

```csharp
namespace PictureMobver.Core.Media;

public sealed record MediaLocation(
    Guid Id,
    Guid AssetId,
    string FullPath,
    long FileSize,
    DateTime LastWriteTimeUtc,
    DateTime IndexedAtUtc,
    bool IsAvailable);
```

Один `MediaAsset` может иметь несколько `MediaLocation`.

Это позволяет:

- обнаруживать один и тот же файл в нескольких каталогах;
- переживать перемещение файла;
- отличать запись в библиотеке от наличия физического файла;
- показывать отсутствующие файлы, не теряя теги и связи;
- в будущем поддержать несколько копий одного изображения.

`MediaAsset` не владеет физическим файлом и не должен самостоятельно удалять его.

### 3.3. Теги и происхождение

Один тег может быть назначен изображению из разных источников. Например, `artist:someone` мог прийти с сайта и быть дополнительно назначен пользователем.

Поэтому происхождение тега хранится отдельно от самой сущности тега.

```csharp
public enum TagOrigin
{
    Local = 0,
    Provider = 1,
    Imported = 2,
    Generated = 3
}
```

`Generated` зарезервирован для возможной будущей автоматической разметки.

---

## 4. Целевая структура проектов

Это целевая логическая структура, а не требование немедленно создать все каталоги или переместить туда существующие классы.

```text
src/
├── PictureMobver.Core/
│   ├── Media/
│   │   ├── MediaAsset.cs
│   │   ├── MediaLocation.cs
│   │   ├── IMediaAssetRegistrar.cs
│   │   ├── MediaMetadata.cs
│   │   ├── MediaIdentity.cs
│   │   └── IMediaAssetRepository.cs
│   ├── Duplicates/
│   │   ├── DuplicateFileRecord.cs
│   │   ├── DuplicateGroup.cs
│   │   ├── MediaRelationship.cs
│   │   ├── DuplicateGroupKind.cs
│   │   └── IDuplicateScanner.cs
│   └── Tags/
│       ├── Tag.cs
│       ├── TagAlias.cs
│       ├── TagParent.cs
│       ├── MediaTagAssignment.cs
│       ├── TagQuery.cs
│       └── ITagRepository.cs
│
├── PictureMobver.Application/
│   ├── Media/
│   │   ├── RegisterMediaAssetUseCase.cs
│   │   └── FindMediaUseCase.cs
│   ├── Duplicates/
│   │   ├── ScanDuplicatesUseCase.cs
│   │   ├── ReviewDuplicateGroupUseCase.cs
│   │   └── ResolveDuplicateUseCase.cs
│   └── Tags/
│       ├── AssignTagsUseCase.cs
│       ├── RemoveTagsUseCase.cs
│       ├── SearchByTagsUseCase.cs
│       ├── MergeTagsUseCase.cs
│       └── GetTagSuggestionsUseCase.cs
│
└── PictureMobver.Infrastructure/
    ├── Media/
    │   ├── MediaAssetRegistrar.cs
    │   ├── SqliteMediaAssetRepository.cs
    │   └── ImageMetadataReader.cs
    ├── Duplicates/
    │   ├── DuplicateScanner.cs
    │   ├── ImageFileHasher.cs
    │   ├── DuplicateMatcher.cs
    │   └── SqliteDuplicateIndexRepository.cs
    └── Tags/
        ├── SqliteTagRepository.cs
        ├── TagNormalizer.cs
        └── TagQueryCompiler.cs
```

Перед реализацией нужно сопоставить эту схему с реальными проектами, namespaces, миграциями и существующими классами. Существующие `DuplicateScanner`, `ImageFileHasher`, `DuplicateMatcher`, BK-tree, SQLite duplicate index и `DuplicateFinderWindow` следует проверить и по возможности расширять, а не дублировать.

---

## 5. SQLite: предварительная схема

Использовать существующую базу данных и действующий механизм миграций. Не удалять старые таблицы Duplicate Finder до проверки успешности переноса данных и работы новой реализации.

### 5.1. `media_assets`

| Колонка | Тип | Ограничения / назначение |
|---|---|---|
| `id` | TEXT | PK, GUID |
| `sha256` | TEXT | NOT NULL, UNIQUE |
| `pixel_hash` | TEXT | NULL |
| `phash` | TEXT | NULL, hex |
| `dhash` | TEXT | NULL, hex |
| `is_animated` | INTEGER | NOT NULL |
| `width` | INTEGER | NOT NULL |
| `height` | INTEGER | NOT NULL |
| `format` | TEXT | NOT NULL |
| `file_size` | INTEGER | NOT NULL |
| `created_at_utc` | TEXT | NOT NULL |
| `last_verified_at_utc` | TEXT | NOT NULL |

Хранить pHash/dHash в hex-строках, чтобы избежать проблем преобразования `ulong` в знаковый `INTEGER` SQLite.

### 5.2. `media_locations`

| Колонка | Тип | Ограничения / назначение |
|---|---|---|
| `id` | TEXT | PK |
| `asset_id` | TEXT | FK → `media_assets.id` |
| `full_path` | TEXT | NOT NULL, UNIQUE, COLLATE NOCASE |
| `file_size` | INTEGER | NOT NULL |
| `last_write_time_utc` | TEXT | NOT NULL |
| `indexed_at_utc` | TEXT | NOT NULL |
| `is_available` | INTEGER | NOT NULL |

При удалении `MediaAsset` поведение FK должно быть выбрано осознанно. Каскадное удаление locations допустимо, но удаление asset не должно происходить при обычном исчезновении файла.

### 5.3. `tags`

| Колонка | Тип | Ограничения / назначение |
|---|---|---|
| `id` | TEXT | PK |
| `namespace` | TEXT | NOT NULL, по умолчанию пустая строка |
| `name` | TEXT | NOT NULL |
| `normalized_name` | TEXT | NOT NULL |
| `description` | TEXT | NULL |
| `created_at_utc` | TEXT | NOT NULL |

Уникальность: `(namespace, normalized_name)`.

### 5.4. `tag_aliases`

| Колонка | Тип | Назначение |
|---|---|---|
| `alias_tag_id` | TEXT | PK/FK на тег-алиас |
| `canonical_tag_id` | TEXT | FK на канонический тег |

Нужна защита от циклов и ссылок тега на самого себя. Алиасы должны разрешаться к каноническому тегу при поиске и назначении.

### 5.5. `tag_parents`

| Колонка | Тип | Назначение |
|---|---|---|
| `child_tag_id` | TEXT | FK |
| `parent_tag_id` | TEXT | FK |

Составной PK: `(child_tag_id, parent_tag_id)`. Самоссылки запрещены. Проверка циклов выполняется в Application/Domain-логике, а не только ограничением БД.

### 5.6. `media_asset_tags`

| Колонка | Тип | Назначение |
|---|---|---|
| `asset_id` | TEXT | FK → `media_assets.id` |
| `tag_id` | TEXT | FK → `tags.id` |
| `origin` | INTEGER/TEXT | Источник назначения |
| `source_id` | TEXT | NULL, идентификатор провайдера/источника |
| `original_tag` | TEXT | NULL, исходное написание |
| `confidence` | REAL | NULL, уверенность для импортированных/сгенерированных данных |
| `created_at_utc` | TEXT | NOT NULL |

Уникальность должна учитывать происхождение и источник. Предварительный ключ: `(asset_id, tag_id, origin, source_id)`. Конкретное поведение для `NULL` в SQLite необходимо учесть при проектировании индекса — при необходимости использовать нормализованное поле источника или частичные уникальные индексы.

### 5.7. `media_relationships`

| Колонка | Тип | Назначение |
|---|---|---|
| `id` | TEXT | PK |
| `source_asset_id` | TEXT | FK |
| `target_asset_id` | TEXT | FK |
| `relationship_type` | TEXT | Тип связи |
| `confidence` | REAL | NULL |
| `phash_distance` | INTEGER | NULL |
| `dhash_distance` | INTEGER | NULL |
| `status` | TEXT | Suggested / Confirmed / Rejected |
| `created_at_utc` | TEXT | NOT NULL |
| `updated_at_utc` | TEXT | NOT NULL |

Запретить self-reference. Уникальность пары и типа связи должна учитывать нормализацию направления, если связь логически неориентированная.

### 5.8. Индексы

Минимальный набор:

- `media_locations(asset_id)`
- `media_asset_tags(asset_id)`
- `media_asset_tags(tag_id)`
- `tag_aliases(canonical_tag_id)`
- `tag_parents(parent_tag_id)`
- `tag_parents(child_tag_id)`
- `media_relationships(source_asset_id, status)`
- `media_relationships(target_asset_id, status)`

Для pHash/dHash обычного B-tree недостаточно для поиска по Hamming distance. Существующий BK-tree или другой индекс следует повторно использовать после проверки его корректности и производительности.

### 5.9. Миграции

Предварительное разбиение:

1. `001_MediaAssets` — `media_assets`, `media_locations`.
2. `002_Tagging` — `tags`, `tag_aliases`, `tag_parents`, `media_asset_tags`.
3. `003_MediaRelationships` — `media_relationships` и индексы.

Миграции должны быть транзакционными, повторно безопасными в рамках принятого механизма миграций и покрыты интеграционными тестами. Нельзя предполагать конкретную систему миграций, пока не проверена текущая реализация проекта.

---

## 6. Tag Engine

### 6.1. Модель Tag

```csharp
namespace PictureMobver.Core.Tags;

public sealed record Tag(
    Guid Id,
    string Namespace,
    string Name,
    string NormalizedName,
    string? Description);
```

Примеры:

```text
artist:some_artist
character:belldandy
series:ah_my_goddess
hair:long
status:favorite
status:to_edit
```

Namespace является частью идентичности тега. `artist:name` и `character:name` — разные теги.

### 6.2. Нормализация

Нормализация должна быть централизована и тестируема.

Предварительные правила:

- trim по краям;
- согласованная нормализация Unicode;
- регистронезависимое сравнение;
- сохранение исходного отображаемого имени;
- namespace хранится отдельно от имени;
- не удалять значимые символы без подтверждённого правила;
- не склеивать автоматически разные теги только из-за похожего написания.

Нормализованное значение используется для поиска и уникальности. Исходное значение сохраняется для отображения и аудита импорта.

### 6.3. Назначение тегов

```csharp
public sealed record MediaTagAssignment(
    Guid AssetId,
    Guid TagId,
    TagOrigin Origin,
    string? SourceId,
    string? OriginalTag,
    double? Confidence,
    DateTime CreatedAtUtc);
```

Принципы:

- Локальный тег пользователя не должен удаляться при обновлении данных провайдера.
- Удаление импортированного тега не должно затрагивать локальное назначение того же тега.
- При повторном импорте не создавать дублирующие назначения.
- Хранить исходный тег провайдера, если он отличается от канонического.
- Bulk tagging должен работать пакетами и поддерживать отмену.

### 6.4. Интерфейс репозитория

```csharp
public interface ITagRepository
{
    Task<Tag?> GetByIdAsync(
        Guid id,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<Tag>> SearchAsync(
        string query,
        int limit,
        CancellationToken cancellationToken);

    Task<Tag> GetOrCreateAsync(
        string ns,
        string name,
        CancellationToken cancellationToken);

    Task AssignAsync(
        IReadOnlyCollection<MediaTagAssignment> assignments,
        CancellationToken cancellationToken);

    Task RemoveAsync(
        Guid assetId,
        Guid tagId,
        TagOrigin? origin,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<MediaTagAssignment>> GetAssetTagsAsync(
        Guid assetId,
        CancellationToken cancellationToken);

    Task MergeAsync(
        Guid sourceTagId,
        Guid targetTagId,
        CancellationToken cancellationToken);
}
```

Сигнатуры предварительные: адаптировать к соглашениям и nullable-политике реального решения.

### 6.5. Алиасы, иерархия и объединение

**Aliases** — разные написания или синонимы одного понятия. При поиске они приводят к каноническому тегу.

**Parent tags** — иерархические связи. Например:

```text
character:belldandy
    └── series:ah_my_goddess
```

Наследование родительских тегов следует вычислять при запросе, а не копировать родительские назначения в `media_asset_tags`.

Объединение тегов должно выполняться транзакционно:

1. Проверить, что source и target различны.
2. Перенести назначения на target без дублирования.
3. Перенести aliases.
4. Перенести parent relations с проверкой циклов и self-reference.
5. Сохранить исходное имя как alias, если это уместно.
6. Удалить source только после успешного переноса всех ссылок.
7. Зафиксировать операцию в одной транзакции.

### 6.6. Поисковый синтаксис

Примеры желаемых запросов:

```text
character:belldandy
character:belldandy hair:long
character:belldandy OR character:skuld
series:ah_my_goddess -status:to_edit
artist:some_artist format:png animated:false
status:favorite width:>1920
```

Ожидаемая семантика:

- условия внутри группы по умолчанию соединяются AND;
- группы OR позволяют объединять альтернативы;
- префикс `-` исключает условие;
- namespace отделяется от имени через `:`;
- метаданные (формат, ширина, анимация и т. п.) могут участвовать в поиске;
- aliases разрешаются в канонические теги;
- наследование parent tags включается явной настройкой запроса.

Предварительная модель:

```csharp
public sealed record TagQuery(
    IReadOnlyList<TagQueryGroup> Groups,
    bool IncludeParentTags = false,
    bool IncludeAliases = true,
    int Limit = 500,
    int Offset = 0);

public sealed record TagQueryGroup(
    IReadOnlyList<TagQueryCondition> Conditions);

public sealed record TagQueryCondition(
    string Namespace,
    string Name,
    bool IsExcluded = false);
```

Для полноценного синтаксиса с метаданными позднее может понадобиться общий AST `MediaSearchQuery`, а не перегружать `TagQuery`.

**Безопасность:** SQL строится только через параметризованные выражения. Нельзя вставлять пользовательский поисковый текст непосредственно в SQL.

---

## 7. Duplicate Manager

### 7.1. Этапы обработки

```text
Discovery
   |
   v
Fingerprinting
   |
   v
Matching
   |
   v
Relationship registration
   |
   v
Human review
   |
   v
Resolution
```

1. **Discovery** — получить список файлов для ручного сканирования.
2. **Fingerprinting** — потоково вычислить SHA-256 и необходимые визуальные признаки.
3. **Matching** — найти точные и вероятные совпадения.
4. **Relationship registration** — записать кандидатов и расстояния.
5. **Human review** — пользователь подтверждает или отклоняет визуальные совпадения.
6. **Resolution** — выполнить выбранное пользователем безопасное действие.

Сканирование запускается вручную. FileSystemWatcher для первой версии не добавлять.

### 7.2. Типы совпадений

| Тип | Метод | Поведение |
|---|---|---|
| Exact | SHA-256 | Точное совпадение байтов |
| Pixel-identical | PixelHash | Возможный будущий этап |
| Perceptual | pHash/dHash | Кандидат на визуальное сходство |
| Resized | Перцептивные признаки/специализированный анализ | Будущий этап |
| Cropped | Специализированный анализ | Будущий этап |
| Edited | Специализированный анализ | Будущий этап |

### 7.3. Правила хеширования

- SHA-256 вычислять потоково.
- Не загружать целый оригинал в память.
- Проверять размер и состояние файла до и после чтения, чтобы обнаруживать изменение файла во время сканирования.
- Учитывать EXIF Orientation перед вычислением визуальных признаков.
- Для анимированных GIF/WebP на первом этапе использовать только SHA-256.
- Не считать одинаковые превью доказательством идентичности оригиналов.
- Не вычислять pHash/dHash для неподдерживаемого или некорректно декодируемого файла; фиксировать причину пропуска.

Предварительные пороги:

- pHash Hamming distance: `8`;
- dHash Hamming distance: `10`.

Это стартовые значения для проверки на реальной коллекции, а не универсальная гарантия совпадения. Пороги следует вынести в настройки позднее, после тестирования на наборе положительных и отрицательных примеров.

### 7.4. Группы и граф связей

Не использовать безусловную транзитивную группировку визуально похожих файлов.

Если A похоже на B, а B похоже на C, это не означает, что A похоже на C.

Рекомендуемая модель:

- точные дубликаты можно группировать по SHA-256;
- визуальные совпадения хранить как попарные связи;
- пользовательские подтверждения и автоматические предложения различать статусом;
- отклонённые совпадения сохранять, чтобы не предлагать их снова без изменения данных/алгоритма.

### 7.5. Модель связи

```csharp
public enum MediaRelationshipStatus
{
    Suggested = 0,
    Confirmed = 1,
    Rejected = 2
}

public sealed record MediaRelationship(
    Guid Id,
    Guid SourceAssetId,
    Guid TargetAssetId,
    string RelationshipType,
    double? Confidence,
    int? PHashDistance,
    int? DHashDistance,
    MediaRelationshipStatus Status,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc);
```

Направление связи должно быть определено явно. Для недирективных связей пара `(A, B)` должна нормализоваться, чтобы `(A, B)` и `(B, A)` не создавали дубликаты.

### 7.6. UI Duplicate Finder

Предлагаемые элементы интерфейса:

- два изображения рядом;
- синхронизированные zoom и scroll;
- путь к каждому файлу;
- размеры, формат, размер файла и дата;
- SHA-256 status;
- pHash/dHash distance;
- кнопки Confirm / Reject / Next;
- фильтр по типу совпадения и статусу;
- возможность открыть файл в обычном viewer.

Никакого автоматического удаления. Все потенциально разрушительные операции требуют отдельного явного подтверждения.

---

## 8. Application use cases

### Media

- `RegisterMediaAssetUseCase`
- `FindMediaUseCase`
- `RefreshMediaLocationUseCase`
- `MarkMediaLocationUnavailableUseCase`

### Duplicates

- `ScanDuplicatesUseCase`
- `ReviewDuplicateGroupUseCase`
- `ConfirmMediaRelationshipUseCase`
- `RejectMediaRelationshipUseCase`
- `ResolveDuplicateUseCase`

### Tags

- `AssignTagsUseCase`
- `RemoveTagsUseCase`
- `SearchByTagsUseCase`
- `MergeTagsUseCase`
- `GetTagSuggestionsUseCase`
- `ImportProviderTagsUseCase`

Use cases должны принимать `CancellationToken`, где операция может быть длительной, и не должны зависеть от UI.

---

## 9. Интеграция с загрузкой и провайдерами

На первом этапе Media Library не должна менять текущую логику загрузки.

После успешного сохранения файла можно добавить отдельный сценарий регистрации:

```text
Download pipeline
    |
    v
File finalized
    |
    v
RegisterMediaAssetUseCase
    |
    +--> SHA-256 / metadata
    |
    +--> MediaAsset + MediaLocation
    |
    +--> Provider tags (если доступны)
```

Важные условия:

- Ошибка регистрации в библиотеке не должна превращать успешно сохранённый файл в ошибку загрузки.
- Регистрация должна быть повторяемой и идемпотентной.
- Не выполнять тяжёлое вычисление визуальных хешей синхронно в UI-потоке.
- Сначала интегрировать один проверенный сценарий, затем остальные.
- Теги провайдера хранить с `TagOrigin.Provider` и идентификатором источника.
- Не терять локальные теги при повторном импорте данных сайта.

---

## 10. Тест-план

### 10.1. Core tests

**Media Identity**
- SHA-256 идентифицирует одинаковые байты.
- Разные байты не объединяются в один asset.
- Несколько locations могут ссылаться на один asset.
- Отсутствие location не уничтожает asset.
- Проверка некорректных размеров и пустых хешей.

**Tags**
- Нормализация регистра и пробелов.
- Namespace является частью идентичности.
- Алиасы разрешаются в канонический тег.
- Запрещены alias self-reference и alias cycles.
- Запрещены parent self-reference и parent cycles.
- Merge одного тега в самого себя отклоняется.
- AND/OR/NOT имеют ожидаемую семантику.
- Повторное назначение не создаёт дубликатов.

**Duplicates**
- Hamming distance рассчитывается корректно.
- Пороговые значения применяются корректно.
- Направление недирективной связи нормализуется.
- Suggested/Confirmed/Rejected не смешиваются.

### 10.2. Infrastructure tests

- Миграции создают все таблицы и индексы.
- Повторный запуск мигратора не повреждает базу.
- Внешние ключи реально включены.
- Ошибка внутри транзакции не оставляет частичный merge.
- SQLite repository корректно обрабатывает конкурирующие назначения.
- SHA-256 вычисляется потоково.
- Изменение файла во время сканирования обнаруживается.
- EXIF Orientation учитывается.
- GIF/WebP не отправляются в неподдерживаемый perceptual pipeline.
- Недоступные файлы корректно отмечаются.
- Старые записи Duplicate Finder не теряются при миграции.

### 10.3. Application tests

- Bulk assignment поддерживает отмену.
- Импорт тегов идемпотентен.
- Локальные теги сохраняются при обновлении provider tags.
- Merge переносит все назначения и связи.
- Confirm/Reject меняют только нужный статус.
- Удаление файла возможно только после явного подтверждения пользователя.
- Поиск корректно работает с пагинацией.

### 10.4. Набор данных для проверки качества

До настройки порогов pHash/dHash подготовить небольшой вручную размеченный набор:

- точные копии;
- перекодированные изображения;
- изменённый размер;
- небольшие изменения цвета/яркости;
- изображения с рамками/водяными знаками;
- обрезанные изображения;
- разные изображения с похожей композицией;
- анимированные файлы.

Оценивать false positives и false negatives. Визуальные совпадения не должны автоматически становиться подтверждёнными дубликатами.

---

## 11. Этапы реализации

### Этап 0. Проверка текущего состояния

До изменения кода:

1. Проверить текущую ветку и рабочее дерево.
2. Проверить реальные проекты и namespaces.
3. Найти SQLite initialization и механизм миграций.
4. Проверить существующие таблицы и индексы.
5. Найти все места создания `SqliteDuplicateIndexRepository`.
6. Проверить фактические реализации:
   - `DuplicateScanner`;
   - `ImageFileHasher`;
   - `DuplicateMatcher`;
   - BK-tree;
   - `IDuplicateIndexRepository`;
   - `SqliteDuplicateIndexRepository`;
   - `DuplicateFinderWindow`.
7. Зафиксировать существующие тесты и известные ограничения.
8. Не делать выводов о наличии функциональности только по именам файлов/классов.

**Результат:** короткий отчёт о соответствии текущего кода этой архитектуре и список минимальных изменений.

### Этап 1. Media Identity foundation

- Добавить Core-модели.
- Добавить миграцию `media_assets` и `media_locations`.
- Реализовать SQLite repository.
- Реализовать потоковую регистрацию по SHA-256.
- Добавить тесты миграции и repository.
- Не менять UI и текущий download pipeline на этом этапе.

### Этап 2. Интеграция Duplicate Manager

- Подключить существующий scanner к Media Identity.
- Сохранить ручной запуск сканирования.
- Добавить хранение попарных отношений.
- Добавить просмотр и подтверждение/отклонение.
- Проверить EXIF и анимированные форматы.
- Не добавлять автоматическое удаление.

### Этап 3. Tag Engine foundation

- Таблицы tags и media_asset_tags.
- CRUD тегов.
- Нормализация.
- Назначение и удаление с учётом происхождения.
- Bulk tagging.
- Тесты SQLite и Application.

### Этап 4. Tag relationships

- Алиасы.
- Parent tags.
- Merge tags.
- Проверка циклов.
- Транзакционные операции.

### Этап 5. Unified Search

- AST поискового запроса.
- AND/OR/NOT.
- Namespace.
- Фильтры метаданных.
- Пагинация.
- Параметризованный SQL compiler.

### Этап 6. Интеграция с провайдерами

- Импорт тегов Booru-провайдеров.
- Сохранение исходных тегов и источника.
- Импорт E-Hentai tags после отдельной проверки его текущего provider pipeline.
- Не затирать локальные теги при обновлении данных.

---

## 12. Git и порядок работ

Предлагаемая ветка для этой работы:

```text
feature/media-library-foundation
```

Но базу ветки нужно выбрать после проверки актуального состояния репозитория и текущей ветки надёжного download pipeline.

Правила:

- `main` не изменять напрямую.
- Rust-порт не изменять.
- Не объединять изменения Media Library с незавершёнными изменениями download pipeline в одном коммите.
- Если SQLite сейчас активно меняется в `feature/reliable-download-pipeline`, сначала согласовать базу ветки и порядок интеграции, чтобы избежать конфликтующих миграций.
- Перед каждым этапом запускать относящиеся к нему тесты.
- Коммиты делать небольшими и тематическими.
- Не удалять старые таблицы и классы до подтверждённой миграции и проверки обратной совместимости.

---

## 13. Критерии готовности первой версии

Первая практически полезная версия считается готовой, когда:

1. Существующий Duplicate Finder продолжает работать.
2. Файлы можно зарегистрировать в Media Library без загрузки оригинала целиком в память.
3. Один asset может иметь несколько физических locations.
4. Точные дубликаты определяются по SHA-256.
5. Визуальные совпадения показываются как предложения, а не как доказанные дубликаты.
6. Пользователь может подтвердить или отклонить визуальную связь.
7. Локальные теги можно создавать, назначать и удалять.
8. Provider tags хранятся отдельно по происхождению.
9. Базовый поиск поддерживает namespace, AND и исключения.
10. Все операции с SQLite покрыты тестами.
11. Нет автоматического удаления файлов.
12. `main` и Rust-порт не затронуты до отдельного согласования.

---

## 14. Ближайшая задача

Начать не с массового создания классов, а с **Этапа 0 — проверки текущего состояния репозитория**.

По итогам проверки подготовить таблицу:

| Область | Что уже есть | Что требуется | Риск |
|---|---|---|---|
| SQLite и миграции | Проверить | Определить безопасное расширение | Конфликт миграций |
| Duplicate scanner | Проверить | Переиспользовать/расширить | Регрессия существующего поиска |
| SHA-256 | Проверить | Потоковая регистрация MediaAsset | Память/повторное чтение |
| pHash/dHash | Проверить | Сохранить и уточнить пороги | Ложные совпадения |
| Tagging | Проверить | Добавить локальный Tag Engine | Конфликт с provider tags |
| UI | Проверить | Минимальное расширение | Слишком широкий рефакторинг |

После этого согласовать точный список файлов и только затем реализовать первый вертикальный срез: **MediaAsset + MediaLocation + SQLite migration + repository + tests**.
