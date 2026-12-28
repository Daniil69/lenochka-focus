using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

sealed partial class DashboardData
{
    static readonly TimeSpan WeeekElapsedCorrection=TimeSpan.FromHours(2);
    internal static long CorrectedElapsedMs(DateTimeOffset now,DateTimeOffset started) {
        // Keep the signed value so the local stopwatch stays at zero until the adjusted start.
        return (long)(now-started-WeeekElapsedCorrection).TotalMilliseconds;
    }
    internal sealed class LiveTimer {
        internal long TaskId;
        internal string Title;
        internal DateTimeOffset Started;
        internal string SessionKey {get{return TaskId.ToString(CultureInfo.InvariantCulture)+":"+Started.UtcDateTime.Ticks.ToString(CultureInfo.InvariantCulture);}}
    }
    internal sealed class LiveResult {
        internal LiveTimer Timer;
        internal bool Searching, UnknownTime;
    }
    internal sealed class LiveScan {
        internal int ProjectId;
        internal int ListMaxPages=4,DetailsPerPass=4;
        internal bool TeamView;
        internal string UserId;
        internal long KnownTask;
        internal DateTimeOffset DirectoryAt=DateTimeOffset.MinValue;
        internal int NextPageOffset;
        internal bool MorePages;
        internal readonly List<Candidate> Candidates=new List<Candidate>();
        internal readonly Dictionary<long,DateTimeOffset> LastChecked=new Dictionary<long,DateTimeOffset>();
    }
    internal sealed class Candidate {
        internal long Id;
        internal string Title;
        internal DateTimeOffset Updated;
    }
    static readonly Regex ExplicitZone=new Regex(@"(?:[zZ]|[+-]\d{2}:?\d{2})\s*\z",RegexOptions.CultureInvariant);

    static bool ParseStart(string value,out DateTimeOffset timestamp) {
        timestamp=default(DateTimeOffset);
        if(String.IsNullOrWhiteSpace(value))return false;
        long unix;
        if(Int64.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out unix)){
            if(value.Length!=10&&value.Length!=13)return false;
            var epoch=new DateTimeOffset(1970,1,1,0,0,0,TimeSpan.Zero);
            timestamp=value.Length==10?epoch.AddSeconds(unix):epoch.AddMilliseconds(unix);
            return true;
        }
        // Some installations return a UTC timestamp without the trailing Z.
        // Use UTC, never the computer's timezone, for that API timestamp.
        return DateTimeOffset.TryParse(value,CultureInfo.InvariantCulture,
            ExplicitZone.IsMatch(value)?DateTimeStyles.None:DateTimeStyles.AssumeUniversal,out timestamp);
    }
    static LiveTimer ReadTimer(object value,string me,string fallback,out bool unknown) {
        unknown=false;
        if(value==null||Flag(Value(value,"isCompleted"))||Flag(Value(value,"isDeleted")))return null;
        var timer=Value(value,"timer");
        if(timer==null||!String.Equals(Str(timer,"userId"),me,StringComparison.OrdinalIgnoreCase))return null;
        long id;
        if(!Int64.TryParse(Str(value,"id"),NumberStyles.None,CultureInfo.InvariantCulture,out id)||id<=0)return null;
        DateTimeOffset started;
        if(!ParseStart(Str(timer,"startedAt"),out started)||started>DateTimeOffset.UtcNow.AddMinutes(2)) {unknown=true;return null;}
        string title=Str(value,"title");
        if(String.IsNullOrWhiteSpace(title))title=fallback;
        if(String.IsNullOrWhiteSpace(title))title="Задача WEEEK";
        return new LiveTimer{TaskId=id,Title=title,Started=started};
    }
    static LiveTimer ReadCandidate(string token,LiveScan scan,long id,string title,Func<string,string,object> read,out bool unknown) {
        try {
            var raw=read("/tm/tasks/"+id.ToString(CultureInfo.InvariantCulture),token);
            return ReadTimer(Value(raw,"task"),scan.UserId,title,out unknown);
        } catch(InvalidDataException e){
            if(e.Message.IndexOf("HTTP 404",StringComparison.Ordinal)<0)throw;
            unknown=false;return null;
        }
    }
    static int CompareCandidate(Candidate a,Candidate b,LiveScan scan) {
        DateTimeOffset aTime,bTime;
        if(!scan.LastChecked.TryGetValue(a.Id,out aTime)||a.Updated>aTime)aTime=DateTimeOffset.MinValue;
        if(!scan.LastChecked.TryGetValue(b.Id,out bTime)||b.Updated>bTime)bTime=DateTimeOffset.MinValue;
        int order=aTime.CompareTo(bTime);
        return order!=0?order:b.Updated.CompareTo(a.Updated);
    }
    internal static LiveResult PollLive(string token,LiveScan scan) {return PollLive(token,scan,Get);}
    static LiveResult PollLive(string token,LiveScan scan,Func<string,string,object> read) {
        bool uncertain=false;
        if(scan.KnownTask>0){
            bool unknown;
            var known=ReadCandidate(token,scan,scan.KnownTask,null,read,out unknown);
            if(known!=null)return new LiveResult{Timer=known};
            uncertain=unknown;
            scan.KnownTask=0;scan.DirectoryAt=DateTimeOffset.MinValue;scan.NextPageOffset=0;
        }
        var now=DateTimeOffset.UtcNow;
        bool justScanned=false;
        if((now-scan.DirectoryAt).TotalSeconds>=36||scan.MorePages){
            int offset=scan.NextPageOffset;
            if(offset==0)scan.Candidates.Clear();
            var seen=new HashSet<long>();foreach(var c in scan.Candidates)seen.Add(c.Id);
            LiveTimer recent=null;
            bool hasMore=false;
            for(int page=0;page<scan.ListMaxPages;page++){
                var list=read("/tm/tasks?completed=0&perPage=50&offset="+offset.ToString(CultureInfo.InvariantCulture)+
                  (scan.ProjectId>0?"&projectId="+scan.ProjectId.ToString(CultureInfo.InvariantCulture):""),token);
                var items=ArrayAt(list,"tasks");
                foreach(var t in items){
                    bool unknown;
                    // If the bulk API supplies this state, no detail request is needed.
                    var live=ReadTimer(t,scan.UserId,null,out unknown);
                    uncertain=uncertain||unknown;
                    if(live!=null&&(recent==null||live.Started>recent.Started))recent=live;
                    // A null/default timer in bulk data does not prove that the detail object is idle.
                    // Keep the detail fallback limited to tasks in the user's visible panel.
                    var row=Parse(t,scan.UserId);
                    long id;
                    if(row==null||(scan.TeamView&&!row.IsMine)||!Int64.TryParse(row.Id,NumberStyles.None,CultureInfo.InvariantCulture,out id)||id<=0||!seen.Add(id))continue;
                    DateTimeOffset updated;
                    ParseStart(Str(t,"updatedAt"),out updated);
                    scan.Candidates.Add(new Candidate{Id=id,Title=row.Title,Updated=updated});
                }
                hasMore=items.Length>0&&Flag(Value(list,"hasMore"));
                offset+=items.Length;
                if(!hasMore||recent!=null)break;
            }
            scan.DirectoryAt=now; scan.MorePages=hasMore; scan.NextPageOffset=hasMore?offset:0;
            justScanned=true;
            if(recent!=null) {
                scan.KnownTask=recent.TaskId;
                return new LiveResult{Timer=recent};
            }
            if(!hasMore&&scan.LastChecked.Count>2000){
                var current=new HashSet<long>();foreach(var c in scan.Candidates)current.Add(c.Id);
                var old=new List<long>();foreach(var id in scan.LastChecked.Keys)if(!current.Contains(id))old.Add(id);
                foreach(var id in old)scan.LastChecked.Remove(id);
            }
        }
        // Details are rate-limited independently of list paging: at most four per poll.
        scan.Candidates.Sort((a,b)=>CompareCandidate(a,b,scan));
        int checkedCount=0; bool waiting=false;
        foreach(var c in scan.Candidates){
            DateTimeOffset last;
            if(scan.LastChecked.TryGetValue(c.Id,out last)&&(now-last).TotalSeconds<36&&c.Updated<=last)continue;
            if(checkedCount>=scan.DetailsPerPass){waiting=true;break;}
            checkedCount++;
            bool unknown;
            var timer=ReadCandidate(token,scan,c.Id,c.Title,read,out unknown);
            scan.LastChecked[c.Id]=DateTimeOffset.UtcNow;
            uncertain=uncertain||unknown;
            if(timer!=null){scan.KnownTask=timer.TaskId;return new LiveResult{Timer=timer};}
        }
        return new LiveResult{Searching=scan.MorePages||waiting||(!justScanned&&(now-scan.DirectoryAt).TotalSeconds>=36),UnknownTime=uncertain};
    }
    internal static int RemoteFocusTest(){
        var js=new JavaScriptSerializer();
        var a=js.DeserializeObject("{\"id\":12,\"title\":\"A\",\"timer\":{\"userId\":\"me\",\"startedAt\":\"2026-12-20T14:12:34+03:00\"}}");
        var b=js.DeserializeObject("{\"id\":12,\"title\":\"A\",\"timer\":null}");
        var c=js.DeserializeObject("{\"id\":13,\"title\":\"B\",\"timer\":{\"userId\":\"other\",\"startedAt\":\"2026-12-20T14:12:34Z\"}}");
        var d=js.DeserializeObject("{\"id\":13,\"title\":\"B\",\"timer\":{\"userId\":\"me\",\"startedAt\":\"bad\"}}");
        bool unknown;
        var live=ReadTimer(a,"me",null,out unknown);
        bool cases=live!=null&&!unknown&&live.TaskId==12&&live.Started.UtcDateTime.Hour==11
            &&ReadTimer(b,"me",null,out unknown)==null&&!unknown&&ReadTimer(c,"me",null,out unknown)==null&&!unknown
            &&ReadTimer(d,"me",null,out unknown)==null&&unknown;
        var time=new FocusSession(3600000);
        time.Start("A",1000-3450000);
        bool elapsed=time.Elapsed(1000)==3450000&&!time.CheckAlert(150999)&&time.CheckAlert(151000)&&!time.CheckAlert(160000);
        var scan=new LiveScan{UserId="me",ProjectId=7};
        var requested=new List<string>();
        bool stopped=false;
        Func<string,string,object> fake=(route,key)=>{
            requested.Add(route);
            if(route.StartsWith("/tm/tasks?",StringComparison.Ordinal)){
                return new Dictionary<string,object>{{"tasks",new[]{js.DeserializeObject("{\"id\":12,\"title\":\"A\",\"authorId\":\"me\",\"timer\":null}"),c}},{"hasMore",false}};
            }
            return new Dictionary<string,object>{{"task",stopped?b:a}};
        };
        var first=PollLive("fake",scan,fake);
        var second=PollLive("fake",scan,fake);
        stopped=true;
        var end=PollLive("fake",scan,fake);
        bool polling=first.Timer!=null&&second.Timer!=null&&first.Timer.SessionKey==second.Timer.SessionKey&&end.Timer==null
            &&requested.Count>=4&&requested[0].IndexOf("projectId=7",StringComparison.Ordinal)>=0
            &&requested[1]=="/tm/tasks/12"&&requested[2]=="/tm/tasks/12"&&!requested.Contains("/tm/tasks/13");
        var stamp=new DateTimeOffset(2026,12,21,0,0,0,TimeSpan.Zero);
        long adjusted=CorrectedElapsedMs(stamp,stamp.AddMinutes(-143));
        long beforeZero=CorrectedElapsedMs(stamp,stamp.AddMinutes(-119));
        var adjustedTimer=new FocusSession(3600000);
        adjustedTimer.Start("A",1000-adjusted);
        bool offset=adjusted==1380000&&beforeZero==-60000&&adjustedTimer.Elapsed(1000)==1380000
            &&!adjustedTimer.CheckAlert(2220999)&&adjustedTimer.CheckAlert(2221000);
        var leading=new FocusSession(3600000);
        leading.Start("A",1000-beforeZero);
        offset=offset&&leading.Elapsed(60999)==0&&leading.Elapsed(61000)==0&&leading.Elapsed(62000)==1000;
        return cases&&elapsed&&polling&&offset?0:50;
    }
}

sealed partial class FocusWindow
{
    readonly CheckBox useRemote=new CheckBox{Checked=true,Text="Таймер из WEEEK",AutoSize=false};
    readonly Label remoteNote=new Label{AutoEllipsis=true};
    readonly Timer remoteTicker=new Timer{Interval=12000};
    readonly HashSet<string> remoteAlerted=new HashSet<string>(StringComparer.Ordinal);
    DashboardData.LiveScan remoteScan;
    string remoteSessionKey;
    long lastRemoteConfirmation;
    long remoteRetryAt;
    bool remoteBusy;
    bool RemoteMode {
        get{return useRemote.Checked&&!trial&&account!=null&&projects.SelectedItem is DashboardData.Project;}
    }
    void SetupRemoteFocus(){
        useRemote.BackColor=Color.Transparent;useRemote.ForeColor=muted;
        remoteNote.BackColor=Color.Transparent;remoteNote.ForeColor=muted;
        remoteNote.Font=new Font("Segoe UI",8f);
        Place(useRemote,193,319,162,24);
        hint.SetToolTip(useRemote,"Показать таймер, который вы запустили в WEEEK.");
        Place(remoteNote,21,347,328,21);
        remoteNote.Text=trial?"Проверочный режим: 5 секунд.":"Таймер вручную, пока WEEEK не подключён.";
        useRemote.Enabled=!trial;
        useRemote.CheckedChanged+=delegate {ResetRemoteScope();};
        remoteTicker.Tick+=delegate {if(RemoteMode)RefreshRemote();};
        remoteTicker.Start();
        FormClosed+=delegate {remoteTicker.Dispose();remoteScan=null;};
    }
    void ResetRemoteScope(){
        bool wasRemote=remoteScan!=null || remoteSessionKey!=null;
        remoteScan=null;remoteSessionKey=null;lastRemoteConfirmation=0;remoteRetryAt=0;
        if(!RemoteMode){
            if(wasRemote)session.Stop();
            remoteNote.Text=trial?"Проверочный режим: 5 секунд.":"Ручной режим.";
            Render();return;
        }
        var p=(DashboardData.Project)projects.SelectedItem;
        session.Stop();input.Clear();
        remoteScan=new DashboardData.LiveScan{ProjectId=p.Id,UserId=account.UserId};
        remoteNote.Text="Ищу твой активный таймер WEEEK…";
        Render();
        RefreshRemote();
    }
    async void RefreshRemote(){
        if(!RemoteMode||remoteBusy||remoteScan==null||Now<remoteRetryAt)return;
        var scan=remoteScan;string keyForRequest=token;
        remoteBusy=true;
        try{
            var result=await Task.Run(()=>DashboardData.PollLive(keyForRequest,scan));
            if(IsDisposed||scan!=remoteScan||!RemoteMode)return;
            lastRemoteConfirmation=Now;
            if(result.Timer==null){
                if(remoteSessionKey!=null)session.Stop();
                remoteSessionKey=null;
                remoteNote.Text=result.UnknownTime?"WEEEK: время старта не удалось прочитать.":
                    result.Searching?"Проверяю следующие задачи WEEEK…":"WEEEK: активный таймер пока не найден.";
            }else{
                var current=result.Timer;
                if(remoteSessionKey!=current.SessionKey){
                    remoteSessionKey=current.SessionKey;
                    long elapsed=DashboardData.CorrectedElapsedMs(DateTimeOffset.UtcNow,current.Started);
                    session.Start(current.Title,Now-elapsed);
                    hint.SetToolTip(title,current.Title);
                }
                remoteNote.Text="WEEEK · поправка к отсчёту −2 ч";
            }
            Render();NotifyIfDue(Now);
        }catch(InvalidDataException ex){
            if(!IsDisposed&&scan==remoteScan){
                remoteRetryAt=Now+(ex.Message.IndexOf("частоту",StringComparison.Ordinal)>=0?60000:12000);
                lastRemoteConfirmation=Now-36000;
                remoteNote.Text="Синхронизация WEEEK: "+ex.Message;
            }
        }catch(Exception){
            if(!IsDisposed&&scan==remoteScan){
                remoteRetryAt=Now+12000;lastRemoteConfirmation=Now-36000;
                remoteNote.Text="Не удалось обновить таймер WEEEK.";
            }
        }finally{
            remoteBusy=false;
            if(!IsDisposed&&scan!=remoteScan&&RemoteMode)RefreshRemote();
        }
    }
}
