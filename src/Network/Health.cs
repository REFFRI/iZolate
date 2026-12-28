using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Controls;

static class Health
{
    internal static string Update = "Проверка обновлений ещё не выполнялась.";
    internal static string Settings = "";
    internal static string UpdateFailure(Exception error) => error switch
    {
        CryptographicException or JsonException or FormatException or InvalidDataException =>
            "Установка отменена. Не удалось подтвердить подпись, версию или целостность пакета.",
        UnauthorizedAccessException => "Нет прав для записи файлов обновления.",
        OperationCanceledException or TimeoutException => "Проверка обновлений прервана или истекло время ожидания.",
        IOException => "Проверь место на диске и доступность файлов. Обновление не установлено.",
        _ => "Не удалось получить обновление. Проверь подключение к серверу."
    };

    internal static string Summary(Plan plan)
    {
        var policy = plan.RejectUnknown ? "отклонять" : "через провайдера";
        return $"Без правила в TUN — {policy}. В схеме замков — {plan.Locked.Length}, без сети — {plan.Offline.Count}.\n" +
            (plan.AutoUpdate ? Update : "Фоновая проверка обновлений выключена.") +
            (Settings.Length == 0 ? "" : "\n" + Settings);
    }

    internal static string Filters(string raw,int locks,int offline)
    {
        var values=raw.Split(' ',StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if(values.Length!=6 || !values.All(s=>int.TryParse(s,out var n) && n>=0))
            throw new InvalidDataException("Нет данных Windows.");
        var counts=values.Select(s=>int.Parse(s,System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        bool match=counts.Take(2).All(i=>i==locks) && counts.Skip(2).All(i=>i==offline);
        return $"Активные фильтры Windows (IPv4 / IPv6)\nЗамки — {counts[0]} / {counts[1]}. Без сети — исходящие {counts[2]} / {counts[3]}, входящие {counts[4]} / {counts[5]}.\n"+
            (match ? "Количество соответствует схеме. Маршрут проверяй по соединениям." :
            "Количество отличается от схемы. Изменения замков применяются при запуске TUN. Проверь, не остались ли старые блокировки.");
    }
}

static partial class Engine
{
    internal static string InspectFilters(int locks,int offline)
    {
        using var guard=Spawn("Guard.exe","status");
        var data=guard.StandardOutput.ReadToEndAsync();
        if(!guard.WaitForExit(5000)){guard.Kill();throw new TimeoutException();}
        if(guard.ExitCode!=0) throw new IOException("Состояние фильтров недоступно.");
        return Health.Filters(data.GetAwaiter().GetResult(),locks,offline);
    }
}

public partial class Board
{
    void FilterCheck(StackPanel panel)
    {
        var label=Note("");
        var check=Btn("Проверить фильтры Windows",()=>{});
        check.Click+=async (_,_)=>{
            check.IsEnabled=false;
            label.Text="Сверяю количество фильтров…";
            int locks=plan.Locked.Length,offline=plan.Offline.Count;
            try {label.Text=await Task.Run(()=>Engine.InspectFilters(locks,offline));}
            catch (Exception ex) when(ex is IOException or TimeoutException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
            {label.Text="Не удалось прочитать состояние фильтров Windows. Проверь права и целостность Guard.exe.";}
            finally {check.IsEnabled=true;}
        };
        panel.Children.Add(check);
        panel.Children.Add(label);
    }
}
