using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

sealed partial class DashboardData
{
    internal sealed class Member {
        internal string UserId,FullName;
        public override string ToString(){return FullName;}
    }
    static Member ParseMember(object value,string me){
        string id=Str(value,"id");
        string label=(Str(value,"firstName")+" "+Str(value,"lastName")).Trim();
        if(id.Length==0||label.Length==0||String.Equals(id,me,StringComparison.OrdinalIgnoreCase))return null;
        return new Member{UserId=id,FullName=label};
    }
    internal static List<Member> FindMembers(string token,string me){
        var response=Get("/ws/members",token);
        var result=new List<Member>();var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var value in ArrayAt(response,"members")){
            var m=ParseMember(value,me);
            if(m!=null&&seen.Add(m.UserId))result.Add(m);
        }
        result.Sort((a,b)=>String.Compare(a.FullName,b.FullName,StringComparison.CurrentCultureIgnoreCase));
        return result;
    }
    internal static LiveScan ForColleague(string user,int project){
        // Reuse the read-only discovery but use a smaller request budget per colleague.
        return new LiveScan {UserId=user,ProjectId=project,ListMaxPages=1,DetailsPerPass=2,TeamView=true};
    }
    internal static int TeamFocusTest(){
        var js=new JavaScriptSerializer();
        var m=ParseMember(js.DeserializeObject("{\"id\":\"a\",\"firstName\":\"Test\",\"lastName\":\"Person\",\"email\":\"notshown\"}"),"me");
        var self=ParseMember(js.DeserializeObject("{\"id\":\"ME\",\"firstName\":\"Private\"}"),"me");
        var anonymous=ParseMember(js.DeserializeObject("{\"id\":\"b\",\"email\":\"notshown\"}"),"me");
        var scan=ForColleague("a",7);
        bool inScope=m!=null&&m.FullName=="Test Person"&&self==null&&anonymous==null&&scan.UserId=="a"&&scan.ProjectId==7&&scan.DetailsPerPass==2;
        var fake=js.DeserializeObject("{\"id\":8,\"title\":\"task\",\"timer\":{\"userId\":\"b\",\"startedAt\":\"2026-12-20T14:12:34Z\"}}");
        bool unknown;
        bool distinguish=ReadTimer(fake,"a",null,out unknown)==null&&!unknown&&ReadTimer(fake,"b",null,out unknown)!=null;
        return inScope&&distinguish?0:60;
    }
}

sealed partial class FocusWindow
{
    readonly GlassButton teamToggle=new GlassButton(),teamChoose=new GlassButton(),teamRefresh=new GlassButton();
    readonly Panel teamPane=new Panel();
    readonly Label teamStatus=new Label();
    readonly ListView teamList=new ListView();
    readonly Timer teamTicker=new Timer{Interval=25000}, teamClock=new Timer{Interval=1000};
    readonly List<DashboardData.Member> teamSelection=new List<DashboardData.Member>();
    List<DashboardData.LiveScan> teamScans=new List<DashboardData.LiveScan>();
    readonly Dictionary<string,DashboardData.LiveTimer> displayedTeamTimers=new Dictionary<string,DashboardData.LiveTimer>(StringComparer.OrdinalIgnoreCase);
    bool teamShowing,teamBusy,choosingTeam;
    int teamGeneration;
    long nextTeamTry;
    bool TeamVisible {get{return teamShowing&&expanded&&WindowState!=FormWindowState.Minimized;}}
    DashboardData.Project TeamProject {get{return projects.SelectedItem as DashboardData.Project;}}
    void SetupTeam(){
        AddDashboard(teamToggle,487,15,125,32); teamToggle.Text="Команда";
        AddDashboard(teamPane,20,178,600,226); teamPane.Visible=false;
        teamChoose.SetBounds(0,0,151,31);teamChoose.Text="Выбрать коллег";teamChoose.Primary=true;
        teamRefresh.SetBounds(157,0,102,31);teamRefresh.Text="Обновить";
        teamStatus.SetBounds(0,39,600,22);teamStatus.ForeColor=muted;teamStatus.AutoEllipsis=true;
        teamList.SetBounds(0,67,600,137);teamList.View=View.Details;teamList.FullRowSelect=true;
        teamList.HeaderStyle=ColumnHeaderStyle.Nonclickable;teamList.BorderStyle=BorderStyle.None;
        teamList.OwnerDraw=true;teamList.HideSelection=false;teamList.ShowItemToolTips=true;
        hint.SetToolTip(teamToggle,"Переключиться между своими задачами и таймерами коллег.");
        hint.SetToolTip(teamChoose,"Выбрать до двух коллег для просмотра доступных таймеров.");
        hint.SetToolTip(teamRefresh,"Повторно проверить доступные таймеры выбранных коллег.");
        teamList.Font=new Font("Segoe UI",10f);teamList.ForeColor=ink;teamList.BackColor=Color.White;
        teamList.Columns.Add("Коллега",153);teamList.Columns.Add("Текущая задача",335);teamList.Columns.Add("Таймер",96);
        teamList.DrawColumnHeader+=delegate(object sender,DrawListViewColumnHeaderEventArgs e){
            using(var b=new SolidBrush(Color.FromArgb(247,235,250)))e.Graphics.FillRectangle(b,e.Bounds);
            TextRenderer.DrawText(e.Graphics,e.Header.Text,e.Font,Rectangle.Inflate(e.Bounds,-8,0),muted,TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis);
        };
        teamList.DrawSubItem+=delegate(object sender,DrawListViewSubItemEventArgs e){
            Color bg=e.Item.Selected?Color.FromArgb(247,215,239):(e.ItemIndex%2==0?Color.White:Color.FromArgb(254,249,253));
            using(var b=new SolidBrush(bg))e.Graphics.FillRectangle(b,e.Bounds);
            TextRenderer.DrawText(e.Graphics,e.SubItem.Text,teamList.Font,Rectangle.Inflate(e.Bounds,-8,0),e.ColumnIndex==0?ink:muted,
                TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix);
        };
        teamPane.Controls.AddRange(new Control[]{teamChoose,teamRefresh,teamStatus,teamList});
        teamToggle.Click+=delegate {ToggleTeam();};
        teamChoose.Click+=delegate {ChooseTeam();};
        teamRefresh.Click+=delegate {RefreshTeam();};
        teamTicker.Tick+=delegate {if(TeamVisible)RefreshTeam();};
        teamClock.Tick+=delegate {if(TeamVisible)UpdateTeamClock();};
        teamTicker.Start();teamClock.Start();
        FormClosed+=delegate {teamTicker.Dispose();teamClock.Dispose();teamScans.Clear();displayedTeamTimers.Clear();};
        SetTeamStatus();
    }
    void ResizeTeam(int available){
        teamToggle.Left=Math.Max(S(347),available-teamToggle.Width-S(18));
        teamPane.Width=Math.Max(S(260),available-S(38));
        teamPane.Height=Math.Max(S(100),dash.ClientSize.Height-teamPane.Top-S(13));
        teamStatus.Width=teamPane.Width;
        teamList.Width=teamPane.Width;teamList.Height=Math.Max(S(45),teamPane.Height-teamList.Top);
        if(teamList.Columns.Count==3)teamList.Columns[1].Width=Math.Max(S(90),teamList.ClientSize.Width-teamList.Columns[0].Width-teamList.Columns[2].Width-S(7));
    }
    void ToggleTeam(){
        teamShowing=!teamShowing;
        teamGeneration++;
        teamToggle.Text=teamShowing?"К задачам":"Команда";
        teamToggle.Selected=teamShowing;teamToggle.Invalidate();
        categoryStrip.Visible=!teamShowing;taskSurface.Visible=!teamShowing;
        teamPane.Visible=teamShowing;
        if(teamShowing){teamPane.BringToFront();SetTeamStatus();RefreshTeam();}
        else ResetTeamScope(false);
        UpdateGroupHeader(); UpdateTrackingButton(); dash.Invalidate(true);
    }
    void SetTeamStatus(){
        teamChoose.Enabled=account!=null&&!choosingTeam;
        teamRefresh.Enabled=account!=null&&TeamProject!=null&&teamSelection.Count>0&&!teamBusy;
        if(account==null)teamStatus.Text="Подключи рабочее пространство WEEEK.";
        else if(TeamProject==null)teamStatus.Text="Выбери проект или «Все доступные проекты».";
        else if(teamSelection.Count==0)teamStatus.Text="Выбери одного или двух коллег.";
        else teamStatus.Text="Область: "+TeamProject.Name+" · без истории и уведомлений.";
    }
    void ResetTeamScope(bool clear){
        teamGeneration++;
        if(clear)teamSelection.Clear();
        teamScans=new List<DashboardData.LiveScan>();
        displayedTeamTimers.Clear();nextTeamTry=0;
        var p=TeamProject;
        if(account!=null&&p!=null)foreach(var m in teamSelection)teamScans.Add(DashboardData.ForColleague(m.UserId,p.Id));
        RenderTeamRows(null);SetTeamStatus();
        if(TeamVisible)RefreshTeam();
    }
    async void ChooseTeam(){
        if(account==null||choosingTeam)return;
        choosingTeam=true;teamChoose.Enabled=false;teamStatus.Text="Загружаю список участников…";
        string currentToken=token,owner=account.UserId;
        List<DashboardData.Member> members;
        try{members=await Task.Run(()=>DashboardData.FindMembers(currentToken,owner));}
        catch(InvalidDataException ex){if(!IsDisposed){teamChoose.Enabled=account!=null;teamStatus.Text=ex.Message;}return;}
        catch(Exception){if(!IsDisposed){teamChoose.Enabled=account!=null;teamStatus.Text="Не удалось прочитать список участников."; }return;}
        finally{choosingTeam=false;}
        if(IsDisposed||token!=currentToken||!TeamVisible){if(!IsDisposed)SetTeamStatus();return;}
        teamChoose.Enabled=true;
        using(var dialog=new Form{Text="Коллеги WEEEK",ClientSize=new Size(400,200),StartPosition=FormStartPosition.CenterParent,
            MinimizeBox=false,MaximizeBox=false,FormBorderStyle=FormBorderStyle.FixedDialog,BackColor=Color.FromArgb(251,240,251)}){
            var prompt=new Label{Text="Выбери до двух коллег. Проверяются только видимые таймеры.",ForeColor=muted};
            prompt.SetBounds(14,14,372,32);
            var first=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList};var second=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList};
            first.SetBounds(16,54,366,25);second.SetBounds(16,91,366,25);
            first.Items.Add("Не выбран");second.Items.Add("Не выбран");
            foreach(var m in members){first.Items.Add(m);second.Items.Add(m);}
            first.SelectedIndex=second.SelectedIndex=0;
            for(int i=0;i<members.Count;i++){
                if(teamSelection.Count>0&&members[i].UserId==teamSelection[0].UserId)first.SelectedIndex=i+1;
                if(teamSelection.Count>1&&members[i].UserId==teamSelection[1].UserId)second.SelectedIndex=i+1;
            }
            var okay=new GlassButton{Text="Сохранить",Primary=true};var cancel=new GlassButton{Text="Отмена"};
            okay.SetBounds(264,148,118,32);cancel.SetBounds(140,148,118,32);
            okay.Click+=delegate{dialog.DialogResult=DialogResult.OK;};cancel.Click+=delegate{dialog.DialogResult=DialogResult.Cancel;};
            dialog.Controls.AddRange(new Control[]{prompt,first,second,okay,cancel});
            if(dialog.ShowDialog(this)!=DialogResult.OK){SetTeamStatus();return;}
            var a=first.SelectedItem as DashboardData.Member;var b=second.SelectedItem as DashboardData.Member;
            teamSelection.Clear();
            if(a!=null)teamSelection.Add(a);
            if(b!=null&&(a==null||!String.Equals(a.UserId,b.UserId,StringComparison.OrdinalIgnoreCase)))teamSelection.Add(b);
        }
        ResetTeamScope(false);
    }
    sealed class TeamSnapshot {
        internal string UserId,Note;
        internal DashboardData.LiveTimer Timer;
    }
    async void RefreshTeam(){
        if(!TeamVisible||teamBusy||account==null||TeamProject==null||teamScans.Count==0||Now<nextTeamTry)return;
        var scans=teamScans;
        var myGeneration=teamGeneration;
        string keyForRequest=token;
        teamBusy=true;teamRefresh.Enabled=false;
        teamStatus.Text="Проверяю таймеры коллег…";
        try{
            var results=await Task.Run(()=>{
                var rows=new List<TeamSnapshot>();
                foreach(var scan in scans){
                    var row=new TeamSnapshot{UserId=scan.UserId};
                    try{
                        var status=DashboardData.PollLive(keyForRequest,scan);
                        row.Timer=status.Timer;
                        row.Note=status.UnknownTime?"Время старта недоступно":status.Searching?"Поиск продолжается":"Нет видимого таймера";
                    }catch(InvalidDataException ex){row.Note=ex.Message.IndexOf("частоту",StringComparison.Ordinal)>=0?"Лимит запросов WEEEK":"Не удалось обновить";}
                    catch(Exception){row.Note="Не удалось обновить";}
                    rows.Add(row);
                    if(row.Note=="Лимит запросов WEEEK")break;
                }
                return rows;
            });
            if(IsDisposed||myGeneration!=teamGeneration||!TeamVisible)return;
            RenderTeamRows(results);
            var project=TeamProject;
            if(results.Exists(r=>r.Note=="Лимит запросов WEEEK"))nextTeamTry=Now+60000;
            teamStatus.Text=project==null?"Проект не выбран.":"Область: "+project.Name+" · проверено в "+DateTime.Now.ToString("HH:mm");
        }finally{
            teamBusy=false;
            if(!IsDisposed){
                teamRefresh.Enabled=account!=null&&TeamProject!=null&&teamSelection.Count>0;
                if(myGeneration!=teamGeneration&&TeamVisible)RefreshTeam();
            }
        }
    }
    void RenderTeamRows(List<TeamSnapshot> rows){
        displayedTeamTimers.Clear();
        teamList.BeginUpdate();teamList.Items.Clear();
        foreach(var m in teamSelection){
            var row=rows==null?null:rows.Find(v=>String.Equals(v.UserId,m.UserId,StringComparison.OrdinalIgnoreCase));
            var item=new ListViewItem(m.FullName){Tag=m.UserId};
            item.SubItems.Add(row==null?"Ожидает проверки":row.Timer==null?row.Note:row.Timer.Title);
            item.SubItems.Add("Нет данных");
            item.ToolTipText=m.FullName+Environment.NewLine+item.SubItems[1].Text;
            if(row!=null&&row.Timer!=null)displayedTeamTimers[m.UserId]=row.Timer;
            teamList.Items.Add(item);
        }
        teamList.EndUpdate();UpdateTeamClock();
    }
    void UpdateTeamClock(){
        foreach(ListViewItem item in teamList.Items){
            DashboardData.LiveTimer remote;
            if(!displayedTeamTimers.TryGetValue(item.Tag as string,out remote))continue;
            var elapsed=TimeSpan.FromMilliseconds(Math.Max(0,DashboardData.ElapsedMs(DateTimeOffset.UtcNow,remote.Started)));
            string value=String.Format("{0:00}:{1:00}:{2:00}",(long)elapsed.TotalHours,elapsed.Minutes,elapsed.Seconds);
            if(item.SubItems[2].Text!=value)item.SubItems[2].Text=value;
        }
    }
}
