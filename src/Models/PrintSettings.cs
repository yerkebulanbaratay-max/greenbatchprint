using System.ComponentModel;
using System.Text.Json;

namespace GreenBatchPrint.Models;

public enum DuplexMode { Нет, ДлиннаяСторона, КороткаяСторона }
public enum ColorMode { КакВДрайвере, Цветная, ЧерноБелая }
public enum PageOrientation { Авто, Книжная, Альбомная }
public enum ScaleMode { Вписать, Уменьшить, РеальныйРазмер, Процент }
public enum PaperKind { КакВДрайвере, A4, A3, A5, Letter, Legal, Свой }
public enum PageSubset { Все, Нечетные, Четные }
public enum AlignMode { Начало, Центр, Конец }
public enum EngineMode { LibreOffice, MicrosoftOffice }

[AttributeUsage(AttributeTargets.Property)]
public sealed class FieldAttribute(string group, string label, string help = "") : Attribute
{
    public string Group { get; } = group;
    public string Label { get; } = label;
    public string Help { get; } = help;
}
public sealed class PrintSettings
{
    [Field("Общие","Копии")] public int Copies { get; set; } = 1;
    [Field("Общие","Подборка комплектами")] public bool Collate { get; set; } = true;
    [Field("Общие","Повторить всю пачку")] public int BatchRepeat { get; set; } = 1;
    [Field("Общие","Диапазон страниц","Пусто — все. Например: 1-5,8,11-13. Номера с 1.")] public string Range { get; set; } = "";
    [Field("Общие","Ориентация")] public PageOrientation Orientation { get; set; }
    [Field("Общие","Двусторонняя печать")] public DuplexMode Duplex { get; set; }
    [Field("Общие","Цвет")] public ColorMode Color { get; set; }
    [Field("Общие","Лоток подачи","Пусто — драйвер. Доступные значения показаны в возможностях принтера.")] public string Tray { get; set; } = "";
    [Field("Общие","Размер бумаги")] public PaperKind Paper { get; set; } = PaperKind.A4;
    [Field("Общие","Ширина своего листа, мм")] public double WidthMm { get; set; } = 210;
    [Field("Общие","Высота своего листа, мм")] public double HeightMm { get; set; } = 297;
    [Field("Общие","Принтер для документа","Пусто — выбранный в главном окне.")] public string Printer { get; set; } = "";
    public string DriverTicketXml { get; set; } = "";
    [Field("Страницы","Масштаб")] public ScaleMode Scale { get; set; } = ScaleMode.Вписать;
    [Field("Страницы","Масштаб, %")] public double ScalePercent { get; set; } = 100;
    [Field("Страницы","Поворот, градусы","0, 90, 180 или 270")] public int Rotation { get; set; }
    [Field("Страницы","Поле слева, мм")] public double MarginLeft { get; set; }
    [Field("Страницы","Поле сверху, мм")] public double MarginTop { get; set; }
    [Field("Страницы","Поле справа, мм")] public double MarginRight { get; set; }
    [Field("Страницы","Поле снизу, мм")] public double MarginBottom { get; set; }
    [Field("Страницы","По горизонтали")] public AlignMode Horizontal { get; set; } = AlignMode.Центр;
    [Field("Страницы","По вертикали")] public AlignMode Vertical { get; set; } = AlignMode.Центр;
    [Field("Страницы","Смещение вправо, мм")] public double OffsetX { get; set; }
    [Field("Страницы","Смещение вниз, мм","Отрицательное число сдвигает вверх.")] public double OffsetY { get; set; }
    [Field("Страницы","Поправка подачи на каждый лист, мм","Для принтера этикеток, который постепенно уводит печать. Каждая этикетка печатается ниже предыдущей на 0,5 мм — введите -0,5; выше — 0,5. Меняет высоту листа, которую получает драйвер.")] public double FeedY { get; set; }
    [Field("Страницы","Страниц на стороне листа","1, 2, 4, 6, 9 или 16")] public int PagesPerSheet { get; set; } = 1;
    [Field("Страницы","Печатать страницы")] public PageSubset Subset { get; set; }
    [Field("Страницы","Обратный порядок страниц")] public bool Reverse { get; set; }
    [Field("Страницы","Рамки страниц")] public bool PageBorder { get; set; }
    [Field("Страницы","Разрешение PDF и изображений, DPI")] public int Dpi { get; set; } = 300;
    [Field("Листы","Брошюра","Фальцовка по 4 страницы. Для сборки задайте дуплекс по короткой стороне.")] public bool Booklet { get; set; }
    [Field("Листы","Сгиб справа")] public bool RightBinding { get; set; }
    [Field("Листы","Метки реза")] public bool CropMarks { get; set; }
    [Field("Листы","Титульный лист пачки")] public bool Cover { get; set; }
    [Field("Листы","Разделительные листы")] public bool Separators { get; set; }
    [Field("Листы","Лист-заглушка при ошибке")] public bool ErrorSheet { get; set; }
    [Field("Листы","Титульный лист для каждой папки")] public bool FolderCovers { get; set; }
    [Field("Листы","Лист в конце пачки")] public bool EndSheet { get; set; }
    [Field("Штампы","Текст водяного знака")] public string Watermark { get; set; } = "";
    [Field("Штампы","Кегль знака, пт")] public double WatermarkSize { get; set; } = 48;
    [Field("Штампы","Наклон знака, градусы")] public double WatermarkAngle { get; set; } = -45;
    [Field("Штампы","Насыщенность, %")] public double WatermarkDarkness { get; set; } = 15;
    [Field("Штампы","Только контур букв")] public bool WatermarkOutline { get; set; }
    [Field("Штампы","Под содержимым")] public bool WatermarkBehind { get; set; }
    [Field("Штампы","Положение знака по горизонтали")] public AlignMode WatermarkHorizontal { get; set; } = AlignMode.Центр;
    [Field("Штампы","Положение знака по вертикали")] public AlignMode WatermarkVertical { get; set; } = AlignMode.Центр;
    [Field("Штампы","Сдвиг знака вправо, мм")] public double WatermarkX { get; set; }
    [Field("Штампы","Сдвиг знака вниз, мм")] public double WatermarkY { get; set; }
    [Field("Штампы","Верхний колонтитул","Метки: {file}, {page}, {pages}, {date}")] public string Header { get; set; } = "";
    [Field("Штампы","Нижний колонтитул","Метки: {file}, {page}, {pages}, {date}")] public string Footer { get; set; } = "";
    [Field("Файлы","Движок Office","LibreOffice бесплатен. MicrosoftOffice требует установленного Office.")] public EngineMode OfficeEngine { get; set; }
    [Field("Файлы","Excel: сетка ячеек (Microsoft Office)")] public bool ExcelGrid { get; set; }
    [Field("Файлы","Excel: заголовки строк (Microsoft Office)")] public bool ExcelHeadings { get; set; }
    [Field("Файлы","Excel: печатать примечания (Microsoft Office)")] public bool ExcelComments { get; set; }
    [Field("Файлы","Excel: весь лист (Microsoft Office)")] public bool ExcelWholeSheet { get; set; }
    [Field("Файлы","Excel: вписать ширину (Microsoft Office)")] public bool ExcelFitWidth { get; set; }
    [Field("Файлы","Word: исправления (Microsoft Office)")] public bool WordMarkup { get; set; }
    [Field("Файлы","Word: обновить поля (Microsoft Office)")] public bool WordFields { get; set; }
    public PrintSettings Clone() => JsonSerializer.Deserialize<PrintSettings>(JsonSerializer.Serialize(this))!;
    public void Validate()
    {
        if(Copies < 1 || BatchRepeat < 1) throw new ArgumentException("Число копий и повторов должно быть положительным.");
        if(!new[]{1,2,4,6,9,16}.Contains(PagesPerSheet)) throw new ArgumentException("Страниц на листе: 1, 2, 4, 6, 9 или 16.");
        if(Dpi is < 72 or > 1200) throw new ArgumentException("DPI должен быть в диапазоне 72–1200.");
        if(!new[]{0,90,180,270}.Contains(Rotation)) throw new ArgumentException("Поворот: 0, 90, 180 или 270.");
        if(ScalePercent <= 0 || ScalePercent > 1000 || WatermarkSize <= 0 || WatermarkDarkness is < 0 or > 100)
            throw new ArgumentException("Проверьте масштаб, кегль и насыщенность.");
        if(WidthMm < 20 || HeightMm < 20 || WidthMm > 5000 || HeightMm > 5000) throw new ArgumentException("Размер листа: 20–5000 мм.");
        if(new[]{MarginLeft,MarginTop,MarginRight,MarginBottom}.Any(x=>x<0)) throw new ArgumentException("Поля не могут быть отрицательными.");
        if(Math.Abs(FeedY)>20) throw new ArgumentException("Поправка подачи: от -20 до 20 мм.");
        foreach(var p in GetType().GetProperties().Where(x=>x.PropertyType==typeof(double)))
            if(!double.IsFinite((double)p.GetValue(this)!)) throw new ArgumentException("Числовые параметры должны быть конечными.");
        if(OfficeEngine==EngineMode.LibreOffice && (ExcelGrid||ExcelHeadings||ExcelComments||ExcelWholeSheet||ExcelFitWidth||WordMarkup||WordFields))
            throw new ArgumentException("Специальные параметры Word/Excel требуют выбора MicrosoftOffice. LibreOffice использует настройки, сохранённые в документе.");
    }
}
public sealed class AppSettings
{
    public PrintSettings Print { get; set; } = new();
    public string Printer { get; set; } = "";
    [Field("Общие","Печатать пачку одним заданием","Все документы уходят на принтер подряд, как один файл. Документы с другим принтером, бумагой или режимом печати отправляются отдельно.")] public bool MergeJobs { get; set; } = true;
    [Field("Общие","Предупреждать о повторной печати","Повтор определяется по содержимому файла, накладная Kaspi — и по номеру заказа. При автоматической печати из папки повторы пропускаются.")] public bool WarnRepeat { get; set; } = true;
    [Field("Файлы","Добавлять файлы из подпапок")] public bool Recursive { get; set; } = true;
    [Field("Файлы","Исключать из папок и архивов","Маски через ;")] public string Exclude { get; set; } = "~$*;*.db;desktop.ini";
    [Field("Файлы","Добавлять вложения EML и MSG")] public bool Attachments { get; set; }
    [Field("Отчёты","Показывать итог после пачки")] public bool ShowReport { get; set; } = true;
    [Field("Отчёты","Печатать отчёт после пачки")] public bool PrintReport { get; set; }
    [Field("Отчёты","Удалять переданные документы из списка")] public bool RemoveSubmitted { get; set; }
    [Field("Отчёты","Сохранять отчёт после пачки")] public bool SaveReport { get; set; } = true;
    [Field("Отчёты","Папка отчётов","Пусто — папка данных программы.")] public string ReportFolder { get; set; } = "";
    [Field("Программа","Восстанавливать список при запуске")] public bool RestoreList { get; set; } = true;
    [Field("Программа","Закрытие окна прячет в трей")] public bool CloseToTray { get; set; }
    [Field("Программа","Запускать вместе с Windows")] public bool Startup { get; set; }
    [Field("Программа","Путь к soffice.exe","Пусто — автоматический поиск LibreOffice.")] public string LibreOffice { get; set; } = "";
    [Field("Программа","Наблюдаемая папка")] public string WatchFolder { get; set; } = "";
    [Field("Программа","Автоматически печатать новые файлы","Действует только при включённом наблюдении в главном окне.")] public bool WatchPrint { get; set; }
    public AppSettings Clone() => JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(this))!;
}
