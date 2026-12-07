# Atoll IDE

Быстрая и лёгкая IDE для Windows с дизайном в стиле JetBrains Fleet («islands»): панели-острова со скруглением и зазорами, тема настраивается слайдерами.

Статус: **в разработке**, до первого релиза. Что сделано и что осталось: [docs/ROADMAP.md](docs/ROADMAP.md).

## Цели

1. Дизайн и простая настройка внешнего вида.
2. Малая нагрузка на компьютер, быстрый старт и открытие файлов.
3. Стандартный набор функций полноценной IDE.

## Планируется

- Языки: C++, C#, Python, TypeScript, JavaScript, PHP, HTML, CSS (через LSP/DAP), плагины для React, WordPress, Unity, Unreal.
- Расширения: данные из экосистемы VS Code (темы, сниппеты, грамматики) и собственные процессные расширения.
- Синхронизация с сервером по SFTP/FTPS: только изменённые файлы в обе стороны.
- ИИ-чат с правкой файлов через diff.
- Тулчейн Microsoft (MSVC, MSBuild, .NET SDK) без установки Visual Studio.

Как устроен проект: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md), расширения для авторов: [docs/extensions.md](docs/extensions.md), безопасность: [docs/SECURITY.md](docs/SECURITY.md).

## Стек

C# + Avalonia, .NET LTS (подтверждён прототипом).

Запуск: `dotnet run --project src/Atoll.App -c Release`, тесты: `dotnet test Atoll.slnx`.

## Лицензия

[MIT](LICENSE).
