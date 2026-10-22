# Сторонние компоненты

Приложение содержит самостоятельно написанный код. Код, графика и средства лицензирования SoftOrbits не включены.

| Компонент | Версия | Лицензия / исходники |
|---|---|---|
| .NET Windows Desktop Runtime | 10.0.13 | Условия и уведомления поставщика в `licenses/dotnet*`; https://github.com/dotnet |
| MimeKit | 4.18.1 | MIT; https://github.com/jstedfast/MimeKit |
| MsgReader | 6.2.0 | MIT; https://github.com/Sicos1977/MSGReader |
| Microsoft.Maui.Graphics, переносимая сборка | 10.0.110 | MIT; https://github.com/dotnet/maui |
| OpenMcdf | 3.3.0 | MPL-2.0, неизменённая библиотека; https://github.com/openmcdf/openmcdf |
| RtfPipe | 2.0.7677.4303 | MIT; https://github.com/erdomke/RtfPipe |
| UTF.Unknown | 2.7.0 | MPL-1.1, неизменённая библиотека; альтернативные лицензии сохранены; https://github.com/CharsetDetector/UTF-unknown |
| HtmlAgilityPack | 1.12.4 | MIT; https://github.com/zzzprojects/html-agility-pack |
| Markdig | 0.42.0 | BSD-2-Clause; https://github.com/xoofx/markdig |
| Microsoft.IO.RecyclableMemoryStream | 3.0.1 | MIT; https://github.com/microsoft/Microsoft.IO.RecyclableMemoryStream |
| BouncyCastle.Cryptography | 2.7.0 | MIT; https://github.com/bcgit/bc-csharp |

Тексты лицензий и уведомления правообладателей находятся в `licenses`. Исходные коды MPL-библиотек доступны в указанных публичных репозиториях соответствующих версий. Код библиотек не модифицировался.

LibreOffice установлен отдельно, не включён в переносимый пакет: https://www.libreoffice.org/about-us/licenses/. Windows, Microsoft Office, AutoCAD и Visio — внешние компоненты со своими условиями использования.

MsgReader и Microsoft.Maui.Graphics подключены как неизменённые переносимые DLL через PackageDownload. Это исключает ненужные для WPF зависимости WinUI, WindowsAppSDK, WebView2 и их runtime. Остальные зависимости зафиксированы в `src/packages.lock.json`.
