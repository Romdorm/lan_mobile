# LAN Tools (Android + Windows)

Приложение для Android: трансляция камеры по локальной сети и передача файлов.
Программа для Windows: вкладки «Файлы» и «Камера».

## Сборка Android
```
./gradlew assembleDebug
```
APK: `app/build/outputs/apk/debug/app-debug.apk`.

## Сборка Windows
```
cd windows
powershell -ExecutionPolicy Bypass -File build.ps1
```
Результат: `dist/LanTools-Windows/LanTools.exe`.

## Функции
- Трансляция камеры (MJPEG) для Windows-приложения LAN Tools.
- Передача файлов через встроенную вкладку «Файлы» (WebView).
- Автообновление приложения из GitHub Releases.
- Автопоиск устройств в локальной сети.
- Вкладка «Телефон» в Windows-приложении: экран Android по USB внутри окна (на базе scrcpy).