using System.Diagnostics;
using System.Runtime.InteropServices;
using GreenBatchPrint.Models;
using GreenBatchPrint.Settings;

namespace GreenBatchPrint.Infrastructure;
public sealed class OfficeConverter
{
    public static string FindLibreOffice(AppSettings app)
    {
        var options=new[]{app.LibreOffice,Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"LibreOffice","program","soffice.exe"),Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),"LibreOffice","program","soffice.exe")};
        return options.FirstOrDefault(File.Exists)??throw new FileNotFoundException("Не найден LibreOffice. Установите бесплатный LibreOffice или укажите путь к soffice.exe в настройках.");
    }
    public static string Convert(string input,string outputDir,PrintSettings settings,AppSettings app,CancellationToken token)
    {
        Directory.CreateDirectory(outputDir);
        if(settings.OfficeEngine==EngineMode.MicrosoftOffice && new[]{".doc",".docx",".docm",".xls",".xlsx",".xlsm",".ppt",".pptx",".pps",".ppsx"}.Contains(Path.GetExtension(input).ToLowerInvariant()))
            return ConvertCom(input,outputDir,settings,token);
        string profile=Path.Combine(outputDir,"lo-profile");
        Directory.CreateDirectory(Path.Combine(profile,"user"));
        File.WriteAllText(Path.Combine(profile,"user","registrymodifications.xcu"),
            """<?xml version="1.0" encoding="UTF-8"?><oor:items xmlns:oor="http://openoffice.org/2001/registry"><item oor:path="/org.openoffice.Office.Common/Security/Scripting"><prop oor:name="MacroSecurityLevel" oor:op="fuse"><value>3</value></prop></item><item oor:path="/org.openoffice.Office.Writer/Content/Update"><prop oor:name="Link" oor:op="fuse"><value>0</value></prop></item><item oor:path="/org.openoffice.Office.Calc/Content/Update"><prop oor:name="Link" oor:op="fuse"><value>0</value></prop></item></oor:items>""");
        var start=new ProcessStartInfo(FindLibreOffice(app)){UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true};
        foreach(string arg in new[]{"-env:UserInstallation="+new Uri(profile+Path.DirectorySeparatorChar).AbsoluteUri,"--headless","--nologo","--nodefault","--norestore","--convert-to","pdf","--outdir",outputDir,input})start.ArgumentList.Add(arg);
        using var p=Process.Start(start)??throw new InvalidOperationException("Не удалось запустить LibreOffice.");
        var stdout=p.StandardOutput.ReadToEndAsync();var stderr=p.StandardError.ReadToEndAsync();
        var watch=Stopwatch.StartNew();
        try
        {
            while(!p.WaitForExit(200))
            {
                token.ThrowIfCancellationRequested();
                if(watch.Elapsed>TimeSpan.FromMinutes(5))throw new TimeoutException("LibreOffice: документ не преобразован за 5 минут. Возможно, файл защищён паролем.");
            }
            string output=Path.Combine(outputDir,Path.GetFileNameWithoutExtension(input)+".pdf");
            if(p.ExitCode!=0||!File.Exists(output))throw new InvalidDataException("LibreOffice не создал PDF: "+stderr.GetAwaiter().GetResult()+" "+stdout.GetAwaiter().GetResult()+" Проверьте формат и защиту документа.");
            return output;
        }
        finally {if(!p.HasExited)try{p.Kill(true);p.WaitForExit(5000);}catch{}}
    }
    private static string ConvertCom(string input,string dir,PrintSettings s,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();string ext=Path.GetExtension(input).ToLowerInvariant();
        string prog=ext.StartsWith(".xl")?"Excel.Application":ext.StartsWith(".pp")?"PowerPoint.Application":"Word.Application";
        var type=Type.GetTypeFromProgID(prog)??throw new InvalidOperationException($"Не установлен {prog}. Выберите LibreOffice.");
        dynamic? app=null,doc=null,wordOptions=null;bool? oldUpdateLinks=null;string output=Path.Combine(dir,"office.pdf");
        try
        {
            app=Activator.CreateInstance(type)!;
            if(!prog.StartsWith("PowerPoint")){app.Visible=false;app.DisplayAlerts=0;}
            else app.DisplayAlerts=1;
            app.AutomationSecurity=3;
            if(prog.StartsWith("Word"))
            {
                wordOptions=app.Options;oldUpdateLinks=(bool)wordOptions.UpdateLinksAtOpen;wordOptions.UpdateLinksAtOpen=false;
                // A nonempty sentinel prevents password prompts; protected files fail without blocking the queue.
                doc=app.Documents.Open(FileName:input,ReadOnly:true,AddToRecentFiles:false,Visible:false,PasswordDocument:"__GreenBatch_no_password__",ConfirmConversions:false);
                if(s.WordFields)doc.Fields.Update();
                doc.ExportAsFixedFormat(OutputFileName:output,ExportFormat:17,Item:s.WordMarkup?7:0);
            }
            else if(prog.StartsWith("Excel"))
            {
                app.AskToUpdateLinks=false;
                doc=app.Workbooks.Open(input,UpdateLinks:0,ReadOnly:true,Password:"__GreenBatch_no_password__",IgnoreReadOnlyRecommended:true,AddToMru:false);
                int count=doc.Worksheets.Count;
                for(int i=1;i<=count;i++)
                {
                    dynamic sheet=doc.Worksheets[i],setup=sheet.PageSetup;
                    try
                    {
                        if(s.ExcelGrid)setup.PrintGridlines=true;
                        if(s.ExcelHeadings)setup.PrintHeadings=true;
                        if(s.ExcelComments)setup.PrintComments=1;
                        if(s.ExcelWholeSheet)setup.PrintArea="";
                        if(s.ExcelFitWidth){setup.Zoom=false;setup.FitToPagesWide=1;setup.FitToPagesTall=false;}
                    }finally{Marshal.FinalReleaseComObject(setup);Marshal.FinalReleaseComObject(sheet);}
                }
                doc.ExportAsFixedFormat(0,output,0,true,s.ExcelWholeSheet);
            }
            else {doc=app.Presentations.Open(input,ReadOnly:-1,Untitled:0,WithWindow:0);doc.SaveAs(output,32);}
            token.ThrowIfCancellationRequested();return output;
        }
        finally
        {
            if(doc!=null){try{if(prog.StartsWith("PowerPoint"))doc.Close();else doc.Close(false);}catch{}try{Marshal.FinalReleaseComObject(doc);}catch{}}
            if(wordOptions!=null){try{if(oldUpdateLinks.HasValue)wordOptions.UpdateLinksAtOpen=oldUpdateLinks.Value;}catch{}try{Marshal.FinalReleaseComObject(wordOptions);}catch{}}
            if(app!=null){try{app.Quit();}catch{}try{Marshal.FinalReleaseComObject(app);}catch{}}
        }
    }
    public static string ConvertDrawing(string input,string dir,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        bool visio=Path.GetExtension(input).StartsWith(".vs",StringComparison.OrdinalIgnoreCase);
        string prog=visio?"Visio.Application":"AutoCAD.Application";
        var type=Type.GetTypeFromProgID(prog)??throw new InvalidOperationException($"Для {Path.GetExtension(input)} требуется установленный {(visio?"Microsoft Visio":"AutoCAD")}.");
        dynamic? app=null,doc=null;string output=Path.Combine(dir,"drawing.pdf");
        try
        {
            app=Activator.CreateInstance(type)!;app.Visible=false;
            if(visio){doc=app.Documents.OpenEx(input,2|64|128);doc.ExportAsFixedFormat(1,output,1,0);}
            else
            {
                doc=app.Documents.Open(input,true);
                doc.SetVariable("BACKGROUNDPLOT",0);
                bool success=doc.Plot.PlotToFile(output,"DWG To PDF.pc3");
                if(!success)throw new InvalidOperationException("AutoCAD не смог выполнить экспорт через DWG To PDF.pc3.");
            }
            if(!File.Exists(output))throw new InvalidDataException("Приложение не создало PDF чертежа.");return output;
        }
        finally
        {
            if(doc!=null){try{if(visio)doc.Close();else doc.Close(false);}catch{}try{Marshal.FinalReleaseComObject(doc);}catch{}}
            if(app!=null){try{app.Quit();}catch{}try{Marshal.FinalReleaseComObject(app);}catch{}}
        }
    }
}
