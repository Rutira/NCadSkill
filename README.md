# NCadSkill

Плагин для nanoCAD x64 25 на .NET 6 (`net6.0-windows`).

## Команды

| Команда | Описание |
|---------|----------|
| NCS_HELLO | Приветственное сообщение |
| NCS_INFO  | Информация о чертеже |
| NCS_VERSION | Вывод версии плагина |

## Сборка (Portable VS Code)

1. Откройте папку `NCadSkill` в Portable VS Code:
   `C:\APP\VSCode\Code.exe NCadSkill.sln`
2. Терминал → Запустить задачу сборки… → `build` (или `build: release`).
   Используется SDK `C:\APP\dotnet-sdk-6.0.428-win-x64`.
3. Пути к nanoCAD SDK и reference assemblies заданы в `NCadSkill.csproj`
   (`C:\APP\NC_SDK_RU_25`, `C:\APP\dotnet-sdk-6.0.428-win-x64`).

## Отладка

1. Запустите nanoCAD (`C:\Program Files\Nanosoft\nanoCAD x64 25.0\nCad.exe`).
2. В VS Code: Run and Debug (F5) → конфигурация `Attach: nanoCAD`
   → выберите процесс `nCad.exe`. Требуется расширение C# Dev Kit.

## Структура проекта

```
NCadSkill/
├── NCadSkill.cs           # Точка входа (IExtensionApplication)
├── NCadSkill.csproj       # Проект .NET 6 (nanoCAD SDK 25)
├── NCadSkill.sln          # Решение Visual Studio
├── Properties/AssemblyInfo.cs
├── Commands/SampleCommands.cs
├── Commands/VersionCommands.cs  # NCS_VERSION — вывод версии плагина
└── README.md
```