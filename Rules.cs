using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.IO;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using J = System.Text.Json.Nodes.JsonObject;

record SiteRule(int Mode, string[] Domains, bool Tcp)
{
    public static bool Browser(string path) => Regex.IsMatch(Path.GetFileName(path), @"^(chrome|msedge|firefox|opera|opera_gx|browser|brave|vivaldi|thorium|chromium|waterfox|librewolf|zen|floorp|yandex|edge|arc|iron|sidekick|avastbrowser|duckduckgo|comet|supermium|palemoon|maxthon)\.exe$", RegexOptions.IgnoreCase);
    public static string[] Parse(string input)
    {
        var items = new HashSet<string>();
        foreach (var value in Regex.Split(input.Trim(), @"[\s,;]+"))
        {
            if (value.Length == 0) continue;
            string host = value.ToLowerInvariant();
            if(host.Contains("://"))
            {
                if(!Uri.TryCreate(value,UriKind.Absolute,out var url) || url.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(url.UserInfo))
                    throw new FormatException("Нужен домен или ссылка HTTP/HTTPS.");
                host=url.Host;
            }
            if (host.StartsWith("*.")) host = host[2..];
            host = host.Trim('.');
            if (!Regex.IsMatch(host, @"^[\p{L}\p{M}0-9.-]+$") || host.Contains("..") || host.Length > 253) throw new FormatException("Укажи домен без пути, например .ru или example.com.");
            try {host = new IdnMapping { UseStd3AsciiRules = true }.GetAscii(host);}
            catch(ArgumentException){throw new FormatException("Проверь написание домена.");}
            if (Uri.CheckHostName(host) != UriHostNameType.Dns) throw new FormatException("Неверное имя сайта.");
            items.Add(host);
        }
        if (items.Count > 500) throw new FormatException("Не более 500 доменов.");
        return items.ToArray();
    }
    public static J Scope(string path, string? group) => group == null ? new J { ["process_path"] = new JsonArray(path) } : new J { ["rule_set"] = group };
    public static void Add(JsonArray rules, Plan plan, string path, Link link, string? group = null)
    {
        var site = plan.Sites.GetValueOrDefault(path);
        bool auto = Browser(path) && plan.Nets.Any(n => n.Id == link.Id && n.Program != null);
        if (site?.Tcp ?? auto)
        {
            var reject = Scope(path, group); reject["network"] = "udp"; reject["port"] = 443; reject["action"] = "reject"; rules.Add(reject);
        }
        if (link.Locked || site == null || site.Mode == 0 || site.Domains.Length == 0) return;
        var sniff = Scope(path, group); sniff["action"] = "sniff"; sniff["sniffer"] = new JsonArray("http", "tls", "quic"); sniff["timeout"] = "500ms"; rules.Add(sniff);
        var match = new J { ["domain_suffix"] = JsonSerializer.SerializeToNode(site.Domains), ["invert"] = site.Mode == 2 };
        rules.Add(new J { ["type"] = "logical", ["mode"] = "and", ["rules"] = new JsonArray(Scope(path, group), match), ["action"] = "route", ["outbound"] = "direct" });
    }
}
public partial class Board
{
    string? browserPath;
    void EditSites(string path){browserPath=path; Navigate(1);}
    void Disconnect(string path, bool block, bool fromMenu = false)
    {
        if (busy || plan.Offline.Contains(path) == block) return;
        if (block && (path.StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase) || path.Equals(Path.Combine(Environment.SystemDirectory, "svchost.exe"), StringComparison.OrdinalIgnoreCase)))
        {
            Notice("Этот процесс обслуживает iZolate или общие службы Windows. Его отключение может нарушить работу сети для других программ."); return;
        }
        if (block && !Ask("Windows заблокирует входящие и исходящие подключения для всех окон этого EXE. Правило сохранится после выхода. Для возврата открой «⋯» → «Вернуть доступ к сети».", "Отключить " + Path.GetFileName(path) + "?", "Отключить", fromMenu ? "offline:" + path : null)) return;
        if (!block && !Engine.Running && plan.Routes.ContainsKey(path) && !Ask("Туннель выключен. Без активного замка приложение сможет выходить через провайдера.", "Вернуть доступ?", "Вернуть", fromMenu ? "online:" + path : null)) return;
        var before = plan.Offline;
        var after = new HashSet<string>(before, StringComparer.OrdinalIgnoreCase);
        if (block) after.Add(path); else after.Remove(path);
        try
        {
            Engine.Guard("offline", after.ToArray()); plan.Offline = after;
            try { plan.Save(); } catch { Engine.Guard("offline", before.ToArray()); plan.Offline = before; throw; }
            selected = null; Render(); tip.Text = block ? "Сеть отключена для " + Path.GetFileName(path) + ". Вернуть доступ можно через «⋯»." : "Отдельная блокировка снята. Другие правила продолжают действовать.";
        }
        catch (Exception ex) { Error(ex); }
    }
}
