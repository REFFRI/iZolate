using System;
using System.Linq;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Microsoft.Win32;

static partial class Profiles
{
    public static (List<Network> items, int rejected) ReadList(string content, string? subId = null)
    {
        content = content.Trim().TrimStart('\ufeff');
        if (!content.Contains("://")) content = Decode(string.Concat(content.Where(c => !char.IsWhiteSpace(c))));
        var list = new List<Network>(); int bad = 0;
        var configs = new HashSet<string>();
        foreach (var line in content.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line.StartsWith("#")) continue;
            try
            {
                var n = Parse(line, "", false).Single();
                if (subId != null) n = n with { SubId = subId };
                if (configs.Add(n.Config)) list.Add(n);
            }
            catch (Exception e) when (e is FormatException or OverflowException or InvalidOperationException) { bad++; }
        }
        if (list.Count == 0) throw new FormatException("Нет подходящих ссылок. Нужен ключ или список ссылок в тексте либо Base64.");
        return (list, bad);
    }
    public static async Task<(string, string)> Subscription(string url)
    {
        using var c = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 2097152 };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("iZolate/" + Updater.CurrentVersion);
        c.DefaultRequestHeaders.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true, NoStore = true };
        using var response = await c.GetAsync(url); response.EnsureSuccessStatusCode();
        var title = response.Headers.TryGetValues("profile-title", out var values) ? values.First() : new Uri(url).Host;
        if (title.StartsWith("base64:", StringComparison.OrdinalIgnoreCase)) try { title = Decode(title[7..]); } catch (FormatException) { title = new Uri(url).Host; }
        return (await response.Content.ReadAsStringAsync(), title);
    }

    static string ServerHost(string cfg)
    {
        try { return JsonNode.Parse(cfg)?["server"]?.ToString() ?? ""; } catch { return ""; }
    }

    // Match exact configurations before trying unique names or hosts on either side.
    // Unavailable choices stay in the plan with their original IDs for a future retry.
    static Dictionary<string,Network> Match(List<Network> existing,List<Network> fresh,bool firstLink)
    {
        var pairs=new Dictionary<string,Network>();
        var candidates=fresh.ToList();
        var remaining=existing.ToList();
        void Pass(Func<Network,string> key)
        {
            var byKey=candidates.GroupBy(key).Where(g=>g.Key!=""&&g.Count()==1).ToDictionary(g=>g.Key,g=>g.Single());
            foreach(var group in remaining.GroupBy(key).ToArray())
            {
                if(group.Count()!=1||!byKey.TryGetValue(group.Key,out var next))continue;
                var old=group.Single();
                pairs.Add(old.Id,next);remaining.Remove(old);candidates.Remove(next);
            }
        }
        string Name(Network n)=>n.Kind+"|"+n.Title.Trim().ToUpperInvariant();
        string Host(Network n)=>ServerHost(n.Config).ToLowerInvariant();
        Pass(n=>n.Config);
        Pass(n=>Host(n)==""?"":Name(n)+"|"+Host(n));
        if(!firstLink)
        {
            Pass(Name);
            Pass(n=>Host(n)==""?"":n.Kind+"|"+Host(n));
        }
        return pairs;
    }
    public static (int added,int updated,int unavailable) MergeSubscription(Plan plan,SubscriptionItem sub,List<Network> incoming,bool import=false)
    {
        var previous=plan.Nets.Where(n=>n.Program==null&&(n.SubId==sub.Id||import&&string.IsNullOrEmpty(n.SubId))).ToList();
        var pairs=Match(previous,incoming,import);
        var chosen=import?incoming:pairs.Values.ToList();
        if(chosen.Count>0)
        {
            var check=new Plan{Nets=chosen};
            foreach(var n in chosen)check.Routes[@"C:\test\"+n.Id+".exe"]=new(n.Id,false);
            using var validation=new Switchboard(check,Array.Empty<string>(),true);
            Engine.Check(validation.Build(check).ToJsonString());
        }
        int changed=0,added=0;
        for(int i=0;i<plan.Nets.Count;i++)
        {
            var old=plan.Nets[i];
            if(!pairs.TryGetValue(old.Id,out var next))continue;
            var merged=next with {Id=old.Id,SubId=sub.Id};
            if(merged!=old)changed++;
            plan.Nets[i]=merged;
        }
        if(import)
        {
            foreach(var n in chosen.Where(n=>!pairs.ContainsValue(n)))
            {
                if(plan.Nets.Any(x=>x.Config==n.Config))continue;
                plan.Nets.Add(n with{SubId=sub.Id});added++;
            }
        }
        int idx=plan.Subscriptions.FindIndex(x=>x.Id==sub.Id);
        var item=sub with {UpdatedAt=DateTime.Now.ToString("dd.MM HH:mm")};
        if(idx<0)plan.Subscriptions.Add(item);else plan.Subscriptions[idx]=item;
        return(added,changed,import?0:previous.Count-pairs.Count);
    }
}

public partial class Board
{
    void ImportSelected(string url,string title,List<Network> selectedItems)
    {
        var sub=plan.Subscriptions.FirstOrDefault(x=>x.Url==url)??
            new SubscriptionItem("sub-"+Guid.NewGuid().ToString("N"),url,string.IsNullOrWhiteSpace(title)?new Uri(url).Host:title);
        var staged=new Plan{Nets=plan.Nets.ToList(),Subscriptions=plan.Subscriptions.ToList()};
        Profiles.MergeSubscription(staged,sub,selectedItems,true);
        CommitServers(staged);
    }
    void CommitServers(Plan staged)
    {
        var oldNets=plan.Nets;var oldSubs=plan.Subscriptions;
        plan.Nets=staged.Nets;plan.Subscriptions=staged.Subscriptions;
        try{plan.Save();}
        catch{plan.Nets=oldNets;plan.Subscriptions=oldSubs;throw;}
        readings.Clear();readingTips.Clear();nextCheck=DateTime.MinValue;
    }

    async void RefreshSubscriptionsClick(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        if (plan.Subscriptions.Count == 0)
        {
            tip.Text="Нет сохранённых подписок. Однократно свяжи выбранные серверы через «＋ Сеть».";
            return;
        }
        await RunSubscriptionRefreshAsync(showSummaryDialog: false);
    }

    void ManageSubscriptionsDialog()
    {
        var w = Dialog("VPN-подписки", out var body);
        body.Children.Add(Note("Обновляются только выбранные серверы. Для изменения выбора открой «＋ Сеть». При удалении подписки серверы останутся."));
        var listPanel = new StackPanel();
        body.Children.Add(listPanel);

        void RenderSubs()
        {
            listPanel.Children.Clear();
            foreach (var s in plan.Subscriptions.ToList())
            {
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
                var del = Btn("Удалить", () =>
                {
                    if (!Edit()) { Notice("Выключи туннель перед удалением подписки."); return; }
                    plan.Subscriptions.RemoveAll(x => x.Id == s.Id);
                    for (int i = 0; i < plan.Nets.Count; i++)
                        if (plan.Nets[i].SubId == s.Id) plan.Nets[i] = plan.Nets[i] with { SubId = null };
                    Save(); RenderSubs();
                });
                del.Padding = new Thickness(10, 5, 10, 5);
                Put(row, del, Dock.Right);
                int cnt = plan.Nets.Count(n => n.SubId == s.Id);
                Put(row, Caption(s.Title, $"Серверов: {cnt}" + (string.IsNullOrEmpty(s.UpdatedAt) ? "" : $"  ·  обновлено {s.UpdatedAt}")));
                listPanel.Children.Add(row);
            }
        }
        RenderSubs();

        if(plan.Subscriptions.Count>0)
            body.Children.Add(Btn("Обновить все",async()=>{w.Close();await RunSubscriptionRefreshAsync(true);},true));
        w.ShowDialog();
    }
    async Task RunSubscriptionRefreshAsync(bool showSummaryDialog)
    {
        if(refreshingSaved){tip.Text="Обновление подписки уже выполняется.";return;}
        if(busy||plan.Subscriptions.Count==0)return;
        busy=true;Render();tip.Text="Обновляю выбранные серверы…";
        int changed=0,missing=0,ok=0;
        var staged=new Plan{Nets=plan.Nets.ToList(),Subscriptions=plan.Subscriptions.ToList()};
        string msg;
        try
        {
            foreach(var sub in plan.Subscriptions.ToList())
            {
                try
                {
                    var (raw,title)=await Profiles.Subscription(sub.Url);
                    var items=Profiles.ReadList(raw,sub.Id).items;
                    var active=sub with {Title=string.IsNullOrWhiteSpace(title)?sub.Title:title};
                    var result=await Task.Run(()=>Profiles.MergeSubscription(staged,active,items));
                    changed+=result.updated;missing+=result.unavailable;ok++;
                }
                catch{ /* Keep the previous selection. Never print subscription URLs. */ }
            }
            if(ok>0)CommitServers(staged);
            msg=$"Подписки  {ok}/{plan.Subscriptions.Count}   ·   Обновлено серверов  {changed}";
            if(ok<plan.Subscriptions.Count)msg+=". Не все подписки доступны, прежние параметры сохранены.";
            if(missing>0)msg+=$". В ответе не найдено {missing}. Их настройки сохранены.";
            if(Engine.Started&&changed>0)msg+=" Перезапусти туннель, чтобы применить изменения.";
        }
        catch{msg="Не удалось сохранить обновление. Прежние настройки сохранены.";}
        finally{busy=false;Render();}
        tip.Text=msg;
        if(showSummaryDialog)Notice(msg,"Обновление подписок");
    }

    void Add(object sender, RoutedEventArgs e)
    {
        if (!Edit()) { Notice("Для добавления сетей сначала выключи iZolate."); return; }
        var w = Dialog("Добавить сеть", out var body);
        var tabs = new DockPanel(); body.Children.Add(tabs);
        var fields = new StackPanel(); body.Children.Add(fields);
        int generation = 0;
        void Accept(List<Network> list)
        {
            if (list.Any(n => n.Program != null && plan.Nets.Any(x => x.Program?.Preset == n.Program.Preset))) throw new FormatException("Этот профиль уже добавлен.");
            var test = new Plan { Nets = list };
            foreach (var n in list) test.Routes[@"C:\test\" + n.Id + ".exe"] = new(n.Id, false);
            using (var validation = new Switchboard(test, Array.Empty<string>(), true)) Engine.Check(validation.Build(test).ToJsonString());
            plan.Nets.AddRange(list);
            try { plan.Save(); } catch { plan.Nets.RemoveRange(plan.Nets.Count - list.Count, list.Count); throw; }
            if (list.Any(IsVpn)) nextCheck = DateTime.MinValue;
            selected = list.First().Id; Render(); w.Close(); left.ScrollToEnd();
        }
        void Vpn()
        {
            int version = ++generation; fields.Children.Clear();
            fields.Children.Add(Note("Вставь ключ VPN или прокси. При вставке HTTPS-ссылки подписка сохранится для последующих обновлений."));
            var input = new TextBox { Height = 72, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxLength = 2097152 };
            fields.Children.Add(input);
            var info = Note("Hysteria 1 и 2, VLESS, Trojan, SOCKS и Base64"); fields.Children.Add(info);
            var results = new StackPanel(); fields.Children.Add(results);
            var btnRow = new DockPanel();
            var load = Btn("Показать серверы", () => { }, true);
            Put(btnRow, load, Dock.Left);
            if (plan.Subscriptions.Count > 0)
            {
                var manage = Btn("Мои подписки (" + plan.Subscriptions.Count + ")", () => { w.Close(); ManageSubscriptionsDialog(); });
                Put(btnRow, manage, Dock.Right);
            }
            fields.Children.Add(btnRow);
            DataObject.AddPastingHandler(input, (s, e) =>
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (w.IsVisible && generation == version && load.IsEnabled && !string.IsNullOrWhiteSpace(input.Text))
                        load.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }));
            });
            input.TextChanged += (s, a) => { results.Children.Clear(); btnRow.Visibility = Visibility.Visible; info.Text = "Проверь список перед добавлением."; };
            load.Click += async (s, a) =>
            {
                load.IsEnabled = input.IsEnabled = false;
                try
                {
                    string rawInput = input.Text.Trim(), data = rawInput, title = "Серверы";
                    string? subUrl = null;
                    if (rawInput.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !rawInput.Contains('\n'))
                    {
                        subUrl = rawInput;
                        info.Text = "Загружаю подписку…";
                        (data, title) = await Profiles.Subscription(rawInput);
                    }
                    if (!w.IsVisible || version != generation) return;
                    var (items, rejected) = Profiles.ReadList(data);
                    var known=plan.Subscriptions.FirstOrDefault(x=>x.Url==subUrl);
                    var available=items.Where(n=>!plan.Nets.Any(x=>x.Config==n.Config&&
                        (subUrl==null||x.SubId!=null&&x.SubId!=known?.Id))).ToList();
                    bool Already(Network n)=>plan.Nets.Any(x=>x.Config==n.Config);
                    info.Text = title + "  ·  " + items.Count + "   Уже добавлено " + items.Count(Already) + (rejected > 0 ? "   Пропущено " + rejected : "")
                        + (subUrl==null?"":"   ·   Сохранятся отмеченные серверы");
                    if (available.Count == 0) return;
                    btnRow.Visibility = Visibility.Collapsed;
                    var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 7) }; results.Children.Add(bar);
                    var searchBox = new TextBox { ToolTip = "Фильтр по названию или протоколу" };
                    var stack = new StackPanel(); var checks = new Dictionary<CheckBox, Network>();
                    var add = Btn("", () => { }, true);
                    void Count() { int n = checks.Keys.Count(x => x.IsChecked == true); add.Content = (subUrl==null?"Добавить выбранные  ·  ":"Сохранить выбранные  ·  ") + n; add.IsEnabled = n > 0; }
                    void Mark(bool mark) { foreach (var c in checks.Keys.Where(x => x.Visibility == Visibility.Visible)) c.IsChecked = mark; Count(); }
                    Put(bar, Btn("Снять", () => Mark(false)), Dock.Right); Put(bar, Btn("Все", () => Mark(true)), Dock.Right); Put(bar, searchBox);
                    foreach (var n in available)
                    {
                        var c = new CheckBox { Content = n.Title + "   ·   " + n.Kind, Padding = new Thickness(6, 5, 0, 5), IsChecked = available.Count == 1 || Already(n), VerticalContentAlignment = VerticalAlignment.Center };
                        checks[c] = n; stack.Children.Add(c); c.Click += (s, e) => Count();
                    }
                    searchBox.TextChanged += (s, e) => { foreach (var (c, n) in checks) c.Visibility = (n.Title + " " + n.Kind).Contains(searchBox.Text, StringComparison.OrdinalIgnoreCase) ? Visibility.Visible : Visibility.Collapsed; };
                    results.Children.Add(new ScrollViewer { Content = stack, MaxHeight = Math.Min(240, SystemParameters.WorkArea.Height * .29), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 0, 0, 12) });
                    results.Children.Add(add); Count();
                    add.Click += (s, e) => { try {
                        var chosen=checks.Where(x=>x.Key.IsChecked==true).Select(x=>x.Value).ToList();
                        if(subUrl==null)Accept(chosen);
                        else
                        {
                            ImportSelected(subUrl,title,chosen);
                            selected=plan.Nets.FirstOrDefault(n=>n.Config==chosen[0].Config)?.Id;
                            Render();w.Close();tip.Text="Подписка сохранена. Обновляй выбранные серверы кнопкой ↻.";
                        }
                    } catch { info.Text="Не удалось проверить или сохранить выбранные серверы."; } };
                }
                catch (Exception ex) { info.Text = ex is HttpRequestException or TaskCanceledException ? "Не удалось получить подписку. Проверь адрес и доступность сервера." : "Не удалось прочитать список. Проверь формат ссылки."; }
                finally { load.IsEnabled = input.IsEnabled = true; }
            };
        }
        void Zap()
        {
            ++generation; fields.Children.Clear();
            PresetPicker(fields, null, n => Accept(new() { n }));
        }
        Put(tabs, Btn("VPN и прокси", Vpn)); Put(tabs, Btn("Запрет", Zap)); Vpn(); w.ShowDialog();
    }

    void PresetPicker(StackPanel fields, Network? current, Action<Network> accept)
    {
        var names = ZapProfile.Names;
        var caption = T("Zapret 2   ·   Flowseal " + ZapProfile.Version, 16, bold: true);
        caption.Margin = new Thickness(0, 20, 0, 0); fields.Children.Add(caption);
        fields.Children.Add(Note("Выбери профиль или запусти автоподбор — iZolate проверит доступность YouTube и Discord на твоём провайдере и покажет лучшие варианты."));
        var list = new ComboBox { ItemsSource = names, SelectedIndex = Math.Max(0, Array.IndexOf(names, current?.Program?.Preset)), Padding = new Thickness(11), MaxDropDownHeight = 320 };
        fields.Children.Add(list);
        var benchBtn = Btn("⚡ Подобрать лучший профиль…", () =>
        {
            OpenZapBenchmark(chosenPreset =>
            {
                int idx = Array.IndexOf(names, chosenPreset);
                if (idx >= 0) list.SelectedIndex = idx;
            });
        });
        benchBtn.Margin = new Thickness(0, 10, 0, 2);
        fields.Children.Add(benchBtn);
        var note = Note("Соедини с этой сетью нужные приложения. Когда отсоединишь последнее, iZolate остановит Запрет.");
        fields.Children.Add(note);
        fields.Children.Add(Btn(current == null ? "Добавить Запрет" : "Сохранить профиль", () =>
        {
            try { ZapProfile.CheckFiles(); accept(ZapProfile.Read(names[list.SelectedIndex])); }
            catch (Exception ex) { note.Text = ex.Message; }
        }, true));
    }
    void ChangePreset(Network n)
    {
        if (!Edit()) { Notice("Для смены профиля сначала выключи iZolate."); return; }
        var w = Dialog("Профиль Запрета", out var body);
        PresetPicker(body, n, next =>
        {
            if (plan.Nets.Any(x => x.Id != n.Id && x.Program?.Preset == next.Program!.Preset)) throw new FormatException("Такой профиль уже добавлен.");
            int i = plan.Nets.IndexOf(n); plan.Nets[i] = next with { Id = n.Id };
            try { plan.Save(); } catch { plan.Nets[i] = n; throw; }
            w.Close(); Render();
        });
        w.ShowDialog();
    }
}
