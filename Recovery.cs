using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Threading;
using System.Windows;

static class Recovery
{
    static readonly Dictionary<string, string> Expected = LoadManifest();

    static Dictionary<string, string> LoadManifest()
    {
        using var stream = typeof(Recovery).Assembly.GetManifestResourceStream("CoreHashes.json")
            ?? throw new InvalidOperationException("Missing embedded CoreHashes.json");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!;
    }

    internal static void Verify(string file)
    {
        if (!Expected.TryGetValue(file, out var expected))
            throw new InvalidOperationException("Неизвестный компонент: " + file);
        var fullPath = Path.Combine(AppContext.BaseDirectory, file);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException("Отсутствует компонент " + file + ". Переустанови полную сборку iZolate.", fullPath);
        if (!string.Equals(Updater.ComputeSha256Hex(fullPath), expected, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Файл " + file + " изменён или повреждён. Восстанови его из актуального архива iZolate.");
    }

    internal static void VerifyAll()
    {
        foreach (var file in Expected.Keys) Verify(file);
    }

    public static int Run()
    {
        const string title = "iZolate · Восстановление";
        using var mutex = new Mutex(true, @"Local\iZolateBoard", out bool first);
        if (!first || NetworkInterface.GetAllNetworkInterfaces().Any(a => a.Name == "iZolate" && a.OperationalStatus == OperationalStatus.Up))
        {
            MessageBox.Show("Останови туннель и полностью выйди из iZolate через трей.", title);
            return 2;
        }
        var result = MessageBox.Show("Снять блокировки iZolate в Windows? Это затронет и другие версии iZolate. Приложения смогут выходить напрямую.\n\nДа — снять замки и «Без сети».\nНет — снять только замки.\nОтмена — оставить всё как есть.\n\nСохранённые замки вернутся при включении туннеля.", title, MessageBoxButton.YesNoCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
        if (result == MessageBoxResult.Cancel) return 0;
        Engine.Guard("clear");
        if (result == MessageBoxResult.Yes)
        {
            try { Engine.Guard("offline"); }
            catch { MessageBox.Show("Замки сняты, но очистить «Без сети» не удалось.", title); return 1; }
            try
            {
                var plan = Plan.Load();
                if (plan.Offline.Count > 0) { plan.Offline.Clear(); plan.Save(); }
            }
            catch { MessageBox.Show("Правила сняты. Не удалось обновить сохранённую схему. Проверь «Без сети» при следующем запуске.", title); return 1; }
        }
        MessageBox.Show(result == MessageBoxResult.Yes ? "Фильтры iZolate сняты. Проверь приложения и перезапусти их при необходимости." : "Замки сняты. Правила «Без сети» сохранены.", title);
        return 0;
    }
}
