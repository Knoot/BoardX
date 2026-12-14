using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using BeatSaberMarkupLanguage.Attributes;
using BeatSaberMarkupLanguage.Settings;
using HarmonyLib;
using HMUI;
using IPA;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SiraUtil.Zenject;
using UnityEngine.SceneManagement;
using Zenject;
#if BS_1_44_1
using GamePlatform = OculusStudios.Platform.Core.IPlatform;
using OculusStudios.Platform.Core;
#else
using GamePlatform = IPlatformUserModel;
#endif

namespace BoardX.FriendsResearch;

[Plugin(RuntimeOptions.SingleStartInit)]
public sealed class Plugin
{
    [Init] public Plugin(Zenjector zenjector) => zenjector.Install<ResearchInstaller>(Location.Menu);
}

internal sealed class ResearchInstaller : Installer
{
    public override void InstallBindings() => Container.BindInterfacesAndSelfTo<Probe>().AsSingle().NonLazy();
}

// No auth, upload, or credential API exists in this module.
internal sealed class Probe : IInitializable, IDisposable, INotifyPropertyChanged
{
    private const string Owner = "BoardX.FriendsResearch.Publication";
    private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    private readonly DiContainer _container;
    private readonly GamePlatform? _platform;
    private readonly GameScenesManager? _scenes;
    private readonly SynchronizationContext? _context = SynchronizationContext.Current;
    private readonly Harmony _harmony = new(Owner);
    private readonly HttpClient _http = new(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false, UseDefaultCredentials = false, UseProxy = false });
    private readonly Dictionary<string, Dataset> _datasets = new();
    private CancellationTokenSource? _run;
    private MethodInfo? _publication;
    private static Probe? _active;
    private string[] _provider = Array.Empty<string>();
    private string[] _immediate = Array.Empty<string>();
    private string _self = "";
    private string _status = "Inactive. Start explicitly; then visit original SS Friends pages.";
    private bool _busy;
    private int _requests;
    private int _generation;
    private bool _disposed;
    public event PropertyChangedEventHandler? PropertyChanged;
    [UIValue("status")] public string Status { get => _status; private set { _status=value; PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(nameof(Status))); } }
#if BS_1_44_1
    private const string GameVersion = "1.44.1";
    private const string ScoreSaberMvid = "c833ed77-e197-456d-8a97-bfd0bf7732b4";
#else
    private const string GameVersion = "1.40.8";
    private const string ScoreSaberMvid = "7a9ca17f-a351-415a-8dfd-45b421c8dbe4";
#endif

    [Inject] public Probe(DiContainer container, [InjectOptional] GamePlatform? platform = null, [InjectOptional] GameScenesManager? scenes = null)
    { _container=container; _platform=platform; _scenes=scenes; }

    public void Initialize()
    {
        BSMLSettings.Instance.AddSettingsMenu("Friends Research II", "BoardX.FriendsResearch.Research.bsml", this);
        if (_scenes != null) _scenes.transitionDidStartEvent += OnTransition;
    }

    private bool Menu => !_disposed && SceneManager.GetActiveScene().name == "MainMenu" && _scenes != null && !_scenes.isInTransition;
    private void OnTransition(GameScenesManager.SceneTransitionType type, float duration) => Stop();

    [UIAction("start")] private async void Start()
    {
        if (!Menu || _busy) return;
        Stop();
        var run = new CancellationTokenSource(TimeSpan.FromMinutes(20));
        _run=run; var generation=++_generation;
        run.Token.Register(() => _context?.Post(_ => { if (ReferenceEquals(_run,run)) Stop(); },null));
        _busy=true;
        try
        {
            if (_context == null || _platform == null || _scenes == null) throw new ResearchBlocked("platform-or-main-context-missing");
            var self=await OwnId(run.Token);
            run.Token.ThrowIfCancellationRequested();
            if (!Menu || generation != _generation) return;
            if (!ValidId(self) || !Steamworks.SteamUser.BLoggedOn()) throw new ResearchBlocked("steam-not-ready");
            var assembly=AppDomain.CurrentDomain.GetAssemblies().SingleOrDefault(x=>x.GetName().Name=="ScoreSaber");
            if (assembly == null || assembly.ManifestModule.ModuleVersionId != Guid.Parse(ScoreSaberMvid)) throw new ResearchBlocked("scoresaber-build-not-verified");
            var provider=await ProviderFriends(assembly);
            var immediate=ImmediateFriends();
            run.Token.ThrowIfCancellationRequested();
            if (!Menu || generation != _generation) return;
            _self=self; _provider=provider; _immediate=immediate;
            Record("provider",new { contract="IPlatformFriendsProvider.GetFriendUserIds", count=_provider.Length, unique=_provider.Distinct().Count(), empty=_provider.Count(string.IsNullOrEmpty), zero=_provider.Count(x=>x=="0"), invalid=_provider.Count(x=>!ValidId(x)), correctCount=_immediate.Length, correctUnique=_immediate.Distinct().Count(), onlyProvider=Clean(_provider).Except(_immediate).Count(), onlyImmediate=_immediate.Except(Clean(_provider)).Count(), outcome="Passed", meaning="readout-only" });
            var type=assembly.GetType("ScoreSaber.Features.Leaderboards.LeaderboardPresentationController");
            var state=assembly.GetType("ScoreSaber.Features.Leaderboards.Domain.LeaderboardScreenState");
            _publication=state == null ? null : type?.GetMethod("LeaderboardStateChanged",Flags,null,new[]{state},null);
            if (_publication == null) throw new ResearchBlocked("publication-contract-missing");
            _active=this;
            _harmony.Patch(_publication,postfix:new HarmonyMethod(typeof(Probe),nameof(AfterPublication)));
            Status="Capturing original Friends. Visit every available page, then return and Compare. Max 4 contexts / 12 pages each.";
        }
        catch (OperationCanceledException) { if (generation==_generation) Stop(); }
        catch (ResearchBlocked error) { if (generation==_generation) { Record("start",new { outcome="Blocked",reason=error.Code }); Stop(); Status="Blocked: "+error.Code; } }
        catch (Exception) { if (generation==_generation) { Record("start",new { outcome="Blocked",reason="contract-or-service-error" }); Stop(); Status="Blocked: contract/service error; no exception body logged."; } }
        finally { _busy=false; }
    }

    private async Task<string> OwnId(CancellationToken token)
    {
#if BS_1_44_1
        await Task.CompletedTask;
        return _platform?.vendor == Vendor.Valve ? (_platform.user?.userId ?? 0).ToString(CultureInfo.InvariantCulture) : "";
#else
        if (_platform is not SteamPlatformUserModel) return "";
        var info=await _platform.GetUserInfo(token);
        return info?.platform == UserInfo.Platform.Steam ? info.platformUserId : "";
#endif
    }

    private async Task<string[]> ProviderFriends(Assembly assembly)
    {
        var type=assembly.GetType("Legato.Platform.Friends.IPlatformFriendsProvider");
        if (type == null) throw new ResearchBlocked("provider-type-missing");
        var instance=_container.TryResolve(type);
        var method=type.GetMethod("GetFriendUserIds");
        if (instance == null || method == null) throw new ResearchBlocked("provider-not-in-menu-container");
        var task=method.Invoke(instance,Array.Empty<object>()) as Task<IReadOnlyList<string>>;
        if (task == null) throw new ResearchBlocked("provider-contract-mismatch");
        var result=await task;
        if (result == null) throw new ResearchBlocked("provider-returned-null");
        if (result.Count>512) throw new ResearchBlocked("provider-count-over-bound");
        return result.ToArray();
    }

    private static string[] ImmediateFriends()
    {
        const Steamworks.EFriendFlags flags=Steamworks.EFriendFlags.k_EFriendFlagImmediate;
        var count=Steamworks.SteamFriends.GetFriendCount(flags);
        if (count<0 || count>512) throw new ResearchBlocked("steam-friend-count-unavailable-or-over-bound");
        var result=new string[count];
        for (var i=0;i<count;i++) result[i]=Steamworks.SteamFriends.GetFriendByIndex(i,flags).m_SteamID.ToString(CultureInfo.InvariantCulture);
        if (result.Any(x=>!ValidId(x))) throw new ResearchBlocked("invalid-immediate-id");
        return result.Distinct(StringComparer.Ordinal).ToArray();
    }

    private static object? Read(object? instance,string name)
    {
        if (instance == null) return null;
        return instance.GetType().GetProperty(name,Flags)?.GetValue(instance) ?? instance.GetType().GetField(name,Flags)?.GetValue(instance);
    }
    private static void AfterPublication(object __instance,object __0)
    {
        var probe=_active;
        if (probe == null || !probe.Menu || probe._run?.IsCancellationRequested != false || probe._busy) return;
        try { probe.Capture(__instance,__0); }
        catch (Exception) { Record("capture",new { outcome="Insufficient Evidence",reason="unmatched-publication-contract" }); }
    }

    private void Capture(object controller,object state)
    {
        if (Read(controller,"_leaderboardViewController") is not ViewController view || !view.isActiveAndEnabled || !view.isActivated) return;
        var session=Read(controller,"_leaderboardSession");
        if (!ReferenceEquals(Read(session,"CurrentState"),state) || !Equals(Read(state,"IsLoaded"),true) || Read(session,"_scope")?.ToString()!="Friends") return;
        var status=Read(state,"Status")?.ToString();
        if (status!="Loaded" && status!="Empty") return;
        var map=Read(state,"Leaderboard"); var info=Read(map,"LeaderboardInfo"); var details=Read(info,"Leaderboard");
        if (Read(info,"BeatmapKey") is not BeatmapKey key || Read(session,"_beatmapKey") is not BeatmapKey selected || !key.Equals(selected)) return;
        var query=Read(Read(session,"_leaderboardLoader"),"_leaderboardQueryService");
        var settings=Read(Read(query,"_settings"),"Current");
        if (Read(settings,"hideNAScoresFromLeaderboard") is not bool hide || Read(session,"_page") is not int page || page<1 || page>12
            || Read(details,"Id") is not int id || id<1 || Read(details,"RealmId") is not int realm
            || Read(info,"SongHash") is not string hash || hash.Length!=40 || Read(details,"GameMode") is not string mode
            || Read(details,"Difficulty") is not int difficulty || Read(state,"CanPageDown") is not bool more
            || Read(map,"Scores") is not IEnumerable scores) throw new ResearchBlocked("snapshot-context-incomplete");
        var context=hash+"|"+mode+"|"+difficulty+"|"+realm+"|"+hide;
        if (!_datasets.TryGetValue(context,out var dataset))
        {
            if (_datasets.Count>=4) throw new ResearchBlocked("context-bound");
            dataset=new Dataset { Index=_datasets.Count+1, MapId=id, Realm=realm, HideNA=hide };
            _datasets.Add(context,dataset);
        }
        var capture=new Capture { Page=page, More=more, You=ToRow(Read(map,"PlayerScore")) };
        foreach (var item in scores) { var row=ToRow(Read(item,"Score")); if (row==null || capture.Rows.Count>=10) throw new ResearchBlocked("invalid-score-shape"); capture.Rows.Add(row); }
        // SS 3.4.2 enables its page-down arrow even on an empty Friends page.
        // Infer an observed end only from the fixed-size response, never from that arrow.
        capture.More=capture.Rows.Count==10;
        if (dataset.Pages.TryGetValue(page,out var previous))
        {
            var same=previous.Rows.Select(x=>(x.Player,x.Score,x.Rank,x.Value)).SequenceEqual(capture.Rows.Select(x=>(x.Player,x.Score,x.Rank,x.Value))) && previous.More==capture.More;
            if (!same) dataset.Changed=true;
        }
        dataset.Pages[page]=capture;
        var complete=Comparison.Complete(dataset.Pages,out var total);
        Record("capture",new { context=dataset.Index,page,rowCount=capture.Rows.Count,terminalInferred=!capture.More,pageDownEnabled=more,ownResult=capture.You!=null,realm,hideNA=hide,complete,observedTotal=complete?(int?)total:null,authoritativeOriginalTotalAvailable=false,changed=dataset.Changed });
        Status="Captured contexts: "+_datasets.Count+"; latest context "+dataset.Index+", page "+page+". Complete: "+complete+". No ID saved.";
    }

    private static Row? ToRow(object? value)
    {
        if (value==null) return null;
        if (Read(Read(value,"Player"),"Id") is not string player || !ValidId(player) || Read(value,"Id") is not int id || id<1
            || Read(value,"Rank") is not int rank || rank<1 || Read(value,"ModifiedScore") is not int score || score<0) throw new ResearchBlocked("row-contract-mismatch");
        return new Row { Player=player, Score=id.ToString(CultureInfo.InvariantCulture), Rank=rank, Value=score };
    }

    [UIAction("compare")] private async void Compare()
    {
        if (!Menu || _run==null || _run.IsCancellationRequested || _busy) return;
        _busy=true; var token=_run.Token; var generation=_generation;
        try
        {
            if (await OwnId(token)!=_self) throw new ResearchBlocked("owner-changed");
            var ss=AppDomain.CurrentDomain.GetAssemblies().Single(x=>x.GetName().Name=="ScoreSaber");
            var now=await ProviderFriends(ss); var current=ImmediateFriends();
            var providerStable=SetEqual(Clean(now),Clean(_provider)); var immediateStable=SetEqual(current,_immediate);
            Record("stability",new { providerStable,immediateStable });
            if (!providerStable || !immediateStable) throw new ResearchBlocked("friends-changed");
            if (_provider.Any(x=>x!="0" && !ValidId(x))) throw new ResearchBlocked("invalid-provider-id");
            foreach (var dataset in _datasets.Values.ToArray())
            {
                token.ThrowIfCancellationRequested();
                if (dataset.Compared || dataset.Changed) { Record("compare-skip",new { context=dataset.Index,reason=dataset.Changed?"publication-changed":"already-compared" }); continue; }
                var variants=new[]{Clean(_provider).Append(_self).Distinct().ToArray(),_immediate.Append(_self).Distinct().ToArray()};
                for (var variant=0;variant<2;variant++)
                {
                    if (variant==1 && SetEqual(variants[0],variants[1])) continue;
                    var ids=variants[variant];
                    if (ids.Length>128 || string.Join(",",ids).Length>6000) throw new ResearchBlocked("anonymous-filter-over-bound");
                    var rows=await LoadLegacy(dataset.MapId,ids,token);
                    token.ThrowIfCancellationRequested();
                    if (await OwnId(token)!=_self || !Menu || generation!=_generation) throw new ResearchBlocked("owner-or-menu-changed");
                    var complete=Comparison.Complete(dataset.Pages,out var total);
                    var original=dataset.Pages.OrderBy(x=>x.Key).SelectMany(x=>x.Value.Rows).ToArray();
                    var originalSelf=original.Count(x=>x.Player==_self);
                    Record("comparison",new { context=dataset.Index,variant=variant==0?"provider-plus-you":"immediate-plus-you",realm=dataset.Realm,hideNA=dataset.HideNA,originalComplete=complete,originalObservedTotal=complete?(int?)total:null,legacyTotal=rows.Count,originalSelfCount=originalSelf,legacySelfCount=rows.Count(x=>x.Player==_self),outsideFilterCount=rows.Count(x=>!ids.Contains(x.Player)),sameFullOrder=complete && original.Select(x=>x.Score).SequenceEqual(rows.Select(x=>x.Score)),sameOrderWithoutYou=complete && original.Select(x=>x.Score).SequenceEqual(rows.Where(x=>x.Player!=_self).Select(x=>x.Score)),ties=rows.Zip(rows.Skip(1),(a,b)=>a.Value==b.Value).Count(x=>x),outcome="Insufficient Evidence",meaning="scenario-comparison-not-global-equivalence" });
                    foreach (var pair in dataset.Pages.OrderBy(x=>x.Key))
                    {
                        Record("page-comparison",new { context=dataset.Index,page=pair.Key,result=Comparison.Compare(pair.Value.Rows,rows,(pair.Key-1)*10),withoutYou=Comparison.Compare(pair.Value.Rows,rows.Where(x=>x.Player!=_self).ToArray(),(pair.Key-1)*10),youPresent=pair.Value.You!=null,youSameScore=pair.Value.You==null?(bool?)null:rows.Any(x=>x.Player==_self && x.Score==pair.Value.You.Score && x.Value==pair.Value.You.Value) });
                    }
                }
                dataset.Compared=true;
            }
            // A final friends/owner read guards against a changing snapshot during network I/O.
            var finalProvider=await ProviderFriends(ss); var finalImmediate=ImmediateFriends();
            var stable=SetEqual(Clean(finalProvider),Clean(_provider)) && SetEqual(finalImmediate,_immediate) && await OwnId(token)==_self;
            token.ThrowIfCancellationRequested();
            if (!Menu || generation!=_generation) return;
            Record("session-comparison-end",new { stable,contexts=_datasets.Count,requests=_requests,outcome=stable?"Passed":"Insufficient Evidence",meaning="comparison-run-only" });
            if (!stable) throw new ResearchBlocked("snapshot-changed-during-comparison");
            Status="Comparison finished. Aggregate JSONL saved in UserData/BoardX.FriendsResearch. Stop clears private RAM. Semantic review still required.";
        }
        catch (OperationCanceledException) { }
        catch (ResearchBlocked error) { if (generation==_generation) { Record("compare",new { outcome="Blocked",reason=error.Code }); Stop(); Status="Blocked: "+error.Code; } }
        catch (Exception) { if (generation==_generation) { Record("compare",new { outcome="Blocked",reason="network-or-contract-error" }); Stop(); Status="Blocked: network/contract error; request URL and body omitted."; } }
        finally { _busy=false; }
    }

    private async Task<List<Row>> LoadLegacy(int mapId,string[] ids,CancellationToken token)
    {
        if (ids.Length==0) return new List<Row>();
        var result=new List<Row>(); int? total=null;
        for (var page=1;page<=12;page++)
        {
            if (++_requests>36) throw new ResearchBlocked("session-request-budget");
            var url="https://scoresaber.com/api/v1/leaderboard/by-id/"+mapId.ToString(CultureInfo.InvariantCulture)+"/scores?withMetadata=true&page="+page+"&friends="+string.Join(",",ids);
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(15));
            using var request=new HttpRequestMessage(HttpMethod.Get,url);
            request.Headers.UserAgent.ParseAdd("BoardX.FriendsResearch/0.0.1");
            var started=System.Diagnostics.Stopwatch.StartNew();
            using var response=await _http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
            Record("http",new { status=(int)response.StatusCode,durationMs=started.ElapsedMilliseconds,page });
            if (!response.IsSuccessStatusCode) throw new ResearchBlocked("anonymous-http-"+(int)response.StatusCode);
            using var stream=await response.Content.ReadAsStreamAsync(); using var buffer=new MemoryStream();
            var block=new byte[8192]; int read;
            while ((read=await stream.ReadAsync(block,0,block.Length,timeout.Token))>0)
            { if (buffer.Length+read>262144) throw new ResearchBlocked("response-size-bound"); buffer.Write(block,0,read); }
            timeout.Token.ThrowIfCancellationRequested();
            buffer.Position=0; using var text=new StreamReader(buffer);
            using var reader=new JsonTextReader(text) { DateParseHandling=DateParseHandling.None,MaxDepth=32 };
            var root=JObject.Load(reader); if (reader.Read()) throw new ResearchBlocked("trailing-json");
            if (root["scores"] is not JArray scores || root["metadata"] is not JObject metadata || metadata.Value<int?>("page")!=page || metadata.Value<int?>("itemsPerPage")!=12) throw new ResearchBlocked("legacy-pagination-shape");
            var count=metadata.Value<int?>("total");
            if (count==null || count<0 || count>ids.Length || (total.HasValue && total!=count)) throw new ResearchBlocked("legacy-total-changed-or-invalid");
            total=count;
            foreach (var row in scores)
            {
                var player=row["leaderboardPlayerInfo"]?.Value<string>("id"); var id=row["id"]?.ToString();
                var rank=row.Value<int?>("rank"); var value=row.Value<long?>("modifiedScore");
                if (player==null || !ids.Contains(player) || id==null || !ValidId(id) || rank is not >0 || value is not >=0) throw new ResearchBlocked("legacy-row-invalid-or-outside-filter");
                result.Add(new Row { Player=player, Score=id, Rank=rank.Value, Value=value.Value });
            }
            if (result.Count>total || scores.Count!=Math.Min(12,total.Value-(page-1)*12)) throw new ResearchBlocked("legacy-page-count");
            if (result.Count==total)
            {
                if (result.Select(x=>x.Player).Distinct().Count()!=result.Count || result.Select(x=>x.Score).Distinct().Count()!=result.Count) throw new ResearchBlocked("legacy-duplicate-rows");
                return result;
            }
            await Task.Delay(200,token);
        }
        throw new ResearchBlocked("legacy-page-bound");
    }

    private static bool ValidId(string? id) => !string.IsNullOrEmpty(id) && id!="0" && id!.Length<=20 && id.All(c=>c>='0' && c<='9');
    private static string[] Clean(IEnumerable<string> ids) => ids.Where(ValidId).Distinct(StringComparer.Ordinal).ToArray();
    private static bool SetEqual(IEnumerable<string> first,IEnumerable<string> second) => new HashSet<string>(first,StringComparer.Ordinal).SetEquals(second);
    private static void Record(string kind,object data)
    {
        try
        {
            var directory=Path.Combine(Environment.CurrentDirectory,"UserData","BoardX.FriendsResearch"); Directory.CreateDirectory(directory);
            File.AppendAllText(Path.Combine(directory,"aggregates-"+GameVersion+".jsonl"),JsonConvert.SerializeObject(new { utc=DateTimeOffset.UtcNow,game=GameVersion,kind,data })+Environment.NewLine);
        }
        catch (Exception) { /* No exception text: it may include local paths. */ }
    }

    [UIAction("stop")] private void Stop()
    {
        ++_generation;
        if (ReferenceEquals(_active,this)) _active=null;
        if (_publication!=null) { _harmony.Unpatch(_publication,HarmonyPatchType.Postfix,Owner); _publication=null; }
        var run=_run; _run=null; run?.Cancel(); run?.Dispose();
        _datasets.Clear(); _provider=Array.Empty<string>(); _immediate=Array.Empty<string>(); _self=""; _requests=0;
        Status="Stopped. Private memory cleared. Start again only in menu.";
    }
    public void Dispose()
    {
        _disposed=true; Stop();
        if (_scenes!=null) _scenes.transitionDidStartEvent-=OnTransition;
        BSMLSettings.Instance.RemoveSettingsMenu(this); _http.Dispose();
    }
    private sealed class Dataset
    {
        internal int Index,MapId,Realm;
        internal bool HideNA,Changed,Compared;
        internal Dictionary<int,Capture> Pages=new();
    }
    private sealed class ResearchBlocked : Exception
    {
        internal string Code { get; }
        internal ResearchBlocked(string code) { Code=code; }
    }
}
