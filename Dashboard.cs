using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

sealed partial class DashboardData
{
    internal sealed class Row {
        internal string Id, Title;
        internal int[] ProjectIds;
        internal DateTime? Due;
        internal bool Authored, Assigned, Management;
        internal bool IsMine {get{return Authored||Assigned;}}
        internal int Group(DateTime now) {
            if (!Due.HasValue) return 4;
            if (Due.Value.Date < now.Date) return 0;
            if (Due.Value.Date == now.Date) return Authored ? 1 : 2;
            return 3;
        }
    }
    internal sealed class Project {
        internal int Id;
        internal string Name;
        public override string ToString() { return Name; }
    }
    internal sealed class Account {
        internal string UserId;
        internal List<Project> Projects = new List<Project>();
    }
    static IDictionary<string,object> Dict(object o) { return o as IDictionary<string,object>; }
    static object Value(object source,string key) { object v; var d=Dict(source); return d!=null&&d.TryGetValue(key,out v)?v:null; }
    static string Str(object source,string key) { return Convert.ToString(Value(source,key), CultureInfo.InvariantCulture); }
    static bool Flag(object o) { return object.Equals(o,true) || object.Equals(o,1) || object.Equals(o,"1") || object.Equals(o,"true"); }
    static object[] ArrayAt(object source,string key) {
        var a = Value(source,key) as object[];
        if(a==null) throw new InvalidDataException("WEEEK вернул неожиданный формат списка.");
        return a;
    }
    static HttpWebRequest Request(string route, string token) {
        var q = (HttpWebRequest)WebRequest.Create("https://api.weeek.net/public/v1"+route);
        q.Method="GET"; q.AllowAutoRedirect=false; q.Timeout=18000; q.ReadWriteTimeout=12000;
        q.Accept="application/json"; q.UserAgent="LenochkaFocus/1.1";
        if(!String.IsNullOrEmpty(token)) q.Headers["Authorization"]="Bearer "+token;
        return q;
    }
    static string NetworkMessage(WebException e) {
        switch(e.Status) {
            case WebExceptionStatus.Timeout: return "WEEEK не ответил за отведённое время.";
            case WebExceptionStatus.NameResolutionFailure: return "Windows не нашёл api.weeek.net (DNS).";
            case WebExceptionStatus.ProxyNameResolutionFailure: return "Windows не нашёл сетевой прокси.";
            case WebExceptionStatus.TrustFailure:
            case WebExceptionStatus.SecureChannelFailure: return "Windows не установил защищённое соединение с WEEEK (TLS).";
            case WebExceptionStatus.ConnectFailure: return "Windows не смог подключиться к api.weeek.net.";
            default: return "Нет связи с WEEEK ("+e.Status+").";
        }
    }
    internal static string CheckNetwork() {
        try {
            using(var res = (HttpWebResponse)Request("/user/me",null).GetResponse())
                return "WEEEK отвечает. Код HTTP "+(int)res.StatusCode+".";
        } catch(WebException e) {
            using(var reply=e.Response as HttpWebResponse) {
                if(reply==null) return NetworkMessage(e);
                int code=(int)reply.StatusCode;
                if(code==401||code==403) return "WEEEK доступен. Для входа нужен ключ.";
                if(code==407) return "Сетевой прокси требует авторизацию (HTTP 407).";
                return "Сервер ответил HTTP "+code+".";
            }
        }
    }
    static object Get(string route,string token)
    {
        return Send(route,token,"GET");
    }
    static object Send(string route,string token,string method)
    {
        var q=Request(route,token);
        q.Method=method;
        if(method=="POST") q.ContentLength=0;
        try {
            using(var res = (HttpWebResponse)q.GetResponse()) {
                if(res.StatusCode!=HttpStatusCode.OK) throw new InvalidDataException("Неожиданный ответ WEEEK.");
                using(var rd=new StreamReader(res.GetResponseStream(),Encoding.UTF8)) {
                    var serializer = new JavaScriptSerializer {MaxJsonLength=8000000,RecursionLimit=60};
                    char[] buf=new char[4096]; var content=new StringBuilder(); int n;
                    while((n=rd.Read(buf,0,buf.Length))>0) {
                        if(content.Length+n>serializer.MaxJsonLength) throw new InvalidDataException("Слишком большой ответ WEEEK.");
                        content.Append(buf,0,n);
                    }
                    var result=serializer.DeserializeObject(content.ToString());
                    if(!Flag(Value(result,"success"))) throw new InvalidDataException("WEEEK не подтвердил запрос.");
                    return result;
                }
            }
        } catch(WebException e) {
            using(var reply=e.Response as HttpWebResponse) {
                int code=reply==null?0:(int)reply.StatusCode;
                if(code==401||code==403) throw new InvalidDataException("Ключ не принят или не даёт доступ.");
                if(code==429) throw new InvalidDataException("WEEEK ограничил частоту запросов. Попробуй позже.");
                if(code!=0) throw new InvalidDataException("WEEEK вернул HTTP "+code+".");
                throw new InvalidDataException(NetworkMessage(e));
            }
        }
    }
    internal static object ReadOne(string token,long id) {
        if(id<=0) throw new InvalidDataException("Неверный ID выбранной задачи.");
        return Get("/tm/tasks/"+id.ToString(CultureInfo.InvariantCulture),token);
    }
    internal static Account Login(string token) {
        var account=new Account();
        account.UserId=Str(Value(Get("/user/me",token),"user"),"id");
        if(String.IsNullOrEmpty(account.UserId)) throw new InvalidDataException("WEEEK не вернул ID профиля.");
        foreach(var p in ArrayAt(Get("/tm/projects",token),"projects")) {
            int id;
            if(Int32.TryParse(Str(p,"id"),out id)&&id>0)
                account.Projects.Add(new Project {Id=id,Name=Str(p,"name")});
        }
        account.Projects.Sort((a,b)=>String.Compare(a.Name,b.Name,StringComparison.CurrentCultureIgnoreCase));
        return account;
    }
    internal static List<Row> Load(string token,string user,int id,out bool partial) {
        var list=new List<Row>(); var seen=new HashSet<string>();
        const int pageSize=50; int offset=0;
        partial=false;
        for(int p=0;p<20;p++) {
            var response=Get("/tm/tasks?completed=0&perPage="+pageSize+"&offset="+offset+(id>0?"&projectId="+id:""),token);
            var items=ArrayAt(response,"tasks");
            foreach(var item in items) {
                var row=Parse(item,user);
                if(row!=null && seen.Add(row.Id)) {
                    if(row.ProjectIds==null&&id>0) row.ProjectIds=new[]{id};
                    list.Add(row);
                }
            }
            if(!Flag(Value(response,"hasMore"))) return list;
            if(items.Length==0) break;
            offset+=items.Length;
        }
        partial=true;
        return list;
    }
    internal static bool IsManagementTitle(string title) {
        return String.Equals((title??"").Trim(),"Менеджмент проекта",StringComparison.OrdinalIgnoreCase);
    }
    internal static readonly List<Project> ExampleProjects=new List<Project> {
        new Project{Id=1,Name="Каталог"}, new Project{Id=2,Name="Презентация"}
    };
    static int[] TaskProjects(object task) {
        var locations=Value(task,"locations") as object[];
        int id;
        if(locations!=null) {
            var ids=new List<int>();
            foreach(var location in locations)
                if(Int32.TryParse(Str(location,"projectId"),NumberStyles.None,CultureInfo.InvariantCulture,out id)&&id>0&&!ids.Contains(id))
                    ids.Add(id);
            if(ids.Count>0||locations.Length==0) return ids.ToArray();
        }
        if(Int32.TryParse(Str(task,"projectId"),NumberStyles.None,CultureInfo.InvariantCulture,out id)&&id>0) return new[]{id};
        var fields=Dict(task);
        return fields!=null&&fields.ContainsKey("projectId")&&Value(task,"projectId")==null?new int[0]:null;
    }
    internal static string ProjectCaption(Row row,List<Project> projects) {
        if(row.ProjectIds==null) return "Проект неизвестен";
        if(row.ProjectIds.Length==0) return "Без проекта";
        var names=new List<string>();
        foreach(int id in row.ProjectIds) {
            var project=projects==null?null:projects.Find(p=>p.Id==id);
            names.Add(project==null||String.IsNullOrWhiteSpace(project.Name)
                ?"Проект №"+id.ToString(CultureInfo.InvariantCulture):project.Name);
        }
        return String.Join(", ",names);
    }
    internal static Row Parse(object t,string me) {
        if(Flag(Value(t,"isCompleted"))||Flag(Value(t,"isDeleted"))) return null;
        string id=Str(t,"id"), title=Str(t,"title");
        bool authored=String.Equals(Str(t,"authorId"),me,StringComparison.OrdinalIgnoreCase);
        bool assigned=false;
        var ids=Value(t,"assignees") as object[];
        if(ids!=null) foreach(var v in ids)
            if(String.Equals(Convert.ToString(v,CultureInfo.InvariantCulture),me,StringComparison.OrdinalIgnoreCase)) assigned=true;
        bool management=IsManagementTitle(title);
        if((!authored&&!assigned&&!management)||id.Length==0||title.Length==0) return null;
        DateTime date;
        DateTime? due=null;
        if(DateTime.TryParseExact(Str(t,"dueDate"),"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out date)) due=date.Date;
        else {
            DateTimeOffset withTime;
            if(DateTimeOffset.TryParse(Str(t,"dueDateTime"),CultureInfo.InvariantCulture,DateTimeStyles.AssumeLocal,out withTime))
                due=withTime.LocalDateTime.Date;
        }
        return new Row{Id=id,Title=title,Authored=authored,Assigned=assigned,Management=management,Due=due,ProjectIds=TaskProjects(t)};
    }
    internal static int SelfTest() {
        var js=new JavaScriptSerializer();
        var now=new DateTime(2026,12,21);
        var a=Parse(js.DeserializeObject("{\"id\":12,\"title\":\"a\",\"authorId\":\"me\",\"assignees\":[\"you\"],\"dueDate\":\"2026-12-21\"}"),"me");
        var b=Parse(js.DeserializeObject("{\"id\":13,\"title\":\"b\",\"authorId\":\"you\",\"assignees\":[\"me\"],\"dueDate\":\"2026-12-20\"}"),"me");
        var c=Parse(js.DeserializeObject("{\"id\":14,\"title\":\"c\",\"assignees\":[\"me\"],\"dueDate\":\"2026-12-21\"}"),"me");
        var d=Parse(js.DeserializeObject("{\"id\":15,\"title\":\"d\",\"assignees\":[\"me\"],\"isCompleted\":true}"),"me");
        var e=Parse(js.DeserializeObject("{\"id\":16,\"title\":\"e\",\"authorId\":\"you\",\"assignees\":[\"you\"]}"),"me");
        var f=Parse(js.DeserializeObject("{\"id\":17,\"title\":\"f\",\"authorId\":\"me\",\"dueDate\":null}"),"me");
        var g=Parse(new Dictionary<string,object>{{"id",18},{"title"," МЕНЕДЖМЕНТ ПРОЕКТА "},{"authorId","other"},{"assignees",new object[]{"other"}},{"dueDate","2026-12-21"}},"me");
        var h=Parse(new Dictionary<string,object>{{"id",19},{"title","Менеджмент проекта APE"},{"authorId","other"}},"me");
        var j=Parse(new Dictionary<string,object>{{"id",20},{"title","Менеджмент проекта"},{"isCompleted",true}},"me");
        var k=Parse(new Dictionary<string,object>{{"id",21},{"title","Менеджмент проекта"},{"authorId","me"}},"me");
        var multi=Parse(js.DeserializeObject("{\"id\":22,\"title\":\"a\",\"authorId\":\"me\",\"projectId\":9,\"locations\":[{\"projectId\":1},{\"projectId\":2},{\"projectId\":1}]}"),"me");
        var legacy=Parse(js.DeserializeObject("{\"id\":23,\"title\":\"a\",\"authorId\":\"me\",\"projectId\":9}"),"me");
        var noProject=Parse(js.DeserializeObject("{\"id\":24,\"title\":\"a\",\"authorId\":\"me\",\"locations\":[]}"),"me");
        bool projects=ProjectCaption(multi,ExampleProjects)=="Каталог, Презентация"
            &&ProjectCaption(legacy,ExampleProjects)=="Проект №9"&&ProjectCaption(noProject,ExampleProjects)=="Без проекта";
        return projects&&a!=null&&a.Group(now)==1&&!a.Assigned&&b!=null&&b.Group(now)==0&&c!=null&&c.Group(now)==2
            &&d==null&&e==null&&f!=null&&f.Group(now)==4&&g!=null&&g.Management&&!g.IsMine
            &&h==null&&j==null&&k!=null&&k.IsMine&&k.Management?0:10;
    }
}

sealed partial class FocusWindow
{
    readonly Panel dash = new Panel();
    readonly GlassButton expand=new GlassButton(), connect=new GlassButton(), refresh=new GlassButton(), preview=new GlassButton(), network=new GlassButton(), mcpProbe=new GlassButton(), taskProbe=new GlassButton();
    readonly TextBox key = new TextBox();
    readonly GlassButton trackTask=new GlassButton();
    readonly GlassButton projectPicker=new GlassButton();
    readonly GlassField keyShell=new GlassField();
    readonly ContextMenuStrip projectMenu=new ContextMenuStrip();
    readonly ComboBox projects = new ComboBox();
    readonly Panel taskSurface = new Panel();
    readonly FlowLayoutPanel categoryStrip=new FlowLayoutPanel();
    readonly Label fetchStatus = new Label(), deskTitle=new Label(), deskSubtitle=new Label();
    readonly Timer syncTimer = new Timer {Interval=60000};
    const int ManagementGroup=5;
    readonly string[] categories = {"Просрочено","Поставил я · сегодня","Мне · сегодня","Дальше","Без срока","Менеджмент"};
    readonly ListView[] lists = new ListView[6];
    readonly GlassButton[] chips = new GlassButton[6];
    readonly int[] chipWidths={91,129,99,69,79,112};
    DashboardData.Account account;
    string token;
    bool fetching, expanded, showingDemo;
    Size compact;
    int? loadedProject;
    int selectedGroup;

    void SetupDashboard() {
        var paper=Color.FromArgb(253,249,254);
        Configure(expand,"Рабочий стол",190,287,166,true);
        expand.AccessibleName="Рабочий стол";
        hint.SetToolTip(expand,"Открыть задачи и таймеры команды WEEEK. Сочетание Ctrl+B.");
        expand.Click+=delegate {ToggleWorkspace();};
        Place(dash,374,8,650,421);
        dash.BackColor=paper; dash.Visible=false; dash.AutoScroll=true;
        deskTitle.Text="Рабочий стол";
        deskTitle.Font=new Font("Segoe UI Semibold",20f);
        deskTitle.ForeColor=ink;
        AddDashboard(deskTitle,18,8,360,38);
        deskSubtitle.Text="WEEEK  /  ТВОИ ЗАДАЧИ";
        deskSubtitle.ForeColor=accent;
        deskSubtitle.Font=new Font("Segoe UI Semibold",8f);
        AddDashboard(deskSubtitle,20,47,440,18);
        MakeDraggable(dash); MakeDraggable(deskTitle); MakeDraggable(deskSubtitle);

        var keyCaption=new Label {Text="КЛЮЧ WEEEK",ForeColor=muted,Font=new Font("Segoe UI Semibold",7.5f)};
        AddDashboard(keyCaption,20,66,200,14);
        key.UseSystemPasswordChar=true; key.MaxLength=1024;
        key.AccessibleName="Ключ WEEEK"; key.BorderStyle=BorderStyle.None;
        key.BackColor=Color.FromArgb(255,251,255); key.ForeColor=ink;
        AddDashboard(keyShell,20,76,210,31);
        keyShell.Controls.Add(key); key.SetBounds(14,7,181,20);
        key.Font=new Font("Segoe UI",10f);
        keyShell.MouseDown+=delegate {if(key.Enabled) key.Focus();};
        key.Enter+=delegate {keyShell.Active=true;keyShell.Invalidate();};
        key.Leave+=delegate {keyShell.Active=false;keyShell.Invalidate();};
        key.KeyDown += delegate(object sender, KeyEventArgs e) { if(e.KeyCode==Keys.Enter) { e.SuppressKeyPress=true; OpenConnection(); } };
        AddDashboard(connect,240,76,108,31); connect.Text="Подключить"; connect.Primary=true;
        AddDashboard(preview,358,76,122,31); preview.Text="Пример панели";
        AddDashboard(taskProbe,487,76,125,31); taskProbe.Text="Таймер задачи"; taskProbe.Enabled=false;
        projects.DropDownStyle=ComboBoxStyle.DropDownList; projects.Enabled=false; projects.AccessibleName="Проект WEEEK";
        projects.Items.Add("Проект WEEEK"); projects.SelectedIndex=0;
        projectMenu.ShowImageMargin=false; projectMenu.ShowCheckMargin=true;
        projectMenu.Renderer=new ToolStripProfessionalRenderer(new GlassMenuColors());
        projectMenu.Font=new Font("Segoe UI",9f);
        AddDashboard(projectPicker,20,111,210,31);
        projectPicker.AccessibleName="Выбрать проект WEEEK";
        projectPicker.Text="Проект WEEEK  ▾"; projectPicker.Enabled=false;
        projectPicker.Click+=delegate {ShowProjects();};
        AddDashboard(refresh,240,111,108,31); refresh.Text="Обновить"; refresh.Enabled=false;
        AddDashboard(network,358,111,122,31); network.Text="Проверить сеть";
        AddDashboard(mcpProbe,487,111,125,31); mcpProbe.Text="Проверить MCP"; mcpProbe.Enabled=false;
        AddDashboard(trackTask,487,146,125,29); trackTask.Text="Старт WEEEK"; trackTask.Primary=true;
        hint.SetToolTip(trackTask,"Выберите реальную задачу. Кнопка запускает или останавливает ваш таймер в WEEEK.");
        trackTask.Click+=delegate {ChangeSelectedTimer();};
        AddDashboard(fetchStatus,20,151,456,22); fetchStatus.ForeColor=muted; fetchStatus.AutoEllipsis=true;
        fetchStatus.Text="Введи ключ WEEEK или посмотри пример.";
        hint.SetToolTip(key,"Ключ из настроек API пространства WEEEK. Хранится в памяти текущего сеанса.");
        hint.SetToolTip(keyCaption,"Ключ из настроек API пространства WEEEK.");
        hint.SetToolTip(connect,"Подключить WEEEK по ключу или отключить текущий сеанс.");
        hint.SetToolTip(projectPicker,"Выбрать проект или показать задачи всех доступных проектов.");
        hint.SetToolTip(preview,"Показать вымышленные задачи для знакомства с панелью.");
        hint.SetToolTip(refresh,"Обновить список задач выбранного проекта.");
        hint.SetToolTip(network,"Проверить доступ к API WEEEK без ключа.");
        hint.SetToolTip(mcpProbe,"Проверить доступные инструменты MCP WEEEK.");
        hint.SetToolTip(taskProbe,"Выберите реальную задачу в списке, затем проверьте структуру её таймера.");
        hint.SetToolTip(fetchStatus,"Состояние синхронизации, подключения и диагностики.");
        AddDashboard(categoryStrip,16,178,612,38);
        categoryStrip.WrapContents=false; categoryStrip.AutoScroll=true; categoryStrip.BackColor=paper;
        AddDashboard(taskSurface,20,223,605,168); taskSurface.BackColor=Color.White;

        string[] explanations={
            "Задачи, дедлайн которых прошёл.","Задачи, которые вы поставили на сегодня.",
            "Задачи, назначенные вам на сегодня.","Задачи с будущим дедлайном.",
            "Задачи, для которых не указан дедлайн.","Доступные задачи с названием «Менеджмент проекта»."
        };
        for(int i=0;i<categories.Length;i++){
            int index=i;
            var chip=new GlassButton {Text=categories[i],Font=new Font("Segoe UI Semibold",8f),
                Width=chipWidths[i],Height=28,Margin=new Padding(2,1,3,1)};
            categoryStrip.Controls.Add(chip); chips[i]=chip;
            hint.SetToolTip(chip,explanations[i]);
            chip.Click+=delegate {SelectGroup(index);};
            var list=new ListView {View=View.Details,FullRowSelect=true,Dock=DockStyle.Fill,HideSelection=false,
                HeaderStyle=ColumnHeaderStyle.Nonclickable,BorderStyle=BorderStyle.None,OwnerDraw=true,MultiSelect=false,ShowItemToolTips=true,
                Font=new Font("Segoe UI",10f),ForeColor=ink,BackColor=Color.White};
            list.Columns.Add("Задача",230); list.Columns.Add("Проект",146);
            list.Columns.Add("Дедлайн",95); list.Columns.Add("Роль",127);
            list.DrawColumnHeader+=delegate(object sender,DrawListViewColumnHeaderEventArgs e) {
                using(var b=new SolidBrush(Color.FromArgb(247,235,250))) e.Graphics.FillRectangle(b,e.Bounds);
                TextRenderer.DrawText(e.Graphics,e.Header.Text,e.Font,Rectangle.Inflate(e.Bounds,-8,0),muted,
                    TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis);
            };
            list.DrawItem+=delegate(object sender,DrawListViewItemEventArgs e) {
                if(list.View!=View.Details) e.DrawDefault=true;
            };
            list.DrawSubItem+=delegate(object sender,DrawListViewSubItemEventArgs e) {
                Color bg=e.Item.Selected?Color.FromArgb(247,215,239):
                    (e.ItemIndex%2==0?Color.White:Color.FromArgb(254,249,253));
                using(var b=new SolidBrush(bg)) e.Graphics.FillRectangle(b,e.Bounds);
                Color fg=e.ColumnIndex==2&&(index==0||(e.Item.Tag is DashboardData.Row&&((DashboardData.Row)e.Item.Tag).Due.HasValue&&((DashboardData.Row)e.Item.Tag).Due.Value.Date<DateTime.Today))?Color.FromArgb(156,37,77):(e.ColumnIndex==0?ink:e.ColumnIndex==1?accent:muted);
                TextRenderer.DrawText(e.Graphics,e.SubItem.Text,list.Font,Rectangle.Inflate(e.Bounds,-8,0),fg,
                    TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix);
            };
            list.SelectedIndexChanged+=delegate {UpdateTrackingButton();};
            taskSurface.Controls.Add(list); lists[i]=list;
            list.Resize+=delegate {
                int width=list.ClientSize.Width;
                list.Columns[1].Width=Math.Max(S(112),width/4);
                list.Columns[0].Width=Math.Max(S(115),width-list.Columns[1].Width-list.Columns[2].Width-list.Columns[3].Width-S(7));
            };
        }
        SelectGroup(0);
        SetupTeam();
        Resize+=delegate { if(expanded) ResizeDashboard(); };
        connect.Click+=delegate { if(account==null) OpenConnection(); else Disconnect(); };
        projects.SelectedIndexChanged+=delegate {UpdateProjectPicker(); if(!fetching) { ResetRemoteScope(); ResetTeamScope(false); Sync(); }};
        refresh.Click+=delegate {Sync();};
        network.Click+=delegate {TestNetwork();};
        mcpProbe.Click+=delegate {ReadMcpCatalog();};
        taskProbe.Click+=delegate {InspectTaskTimer();};
        preview.Click+=delegate {
            var day=DateTime.Today;
            loadedProject=null;
            showingDemo=true;
            ShowRows(new List<DashboardData.Row> {
                new DashboardData.Row{Id="1",ProjectIds=new[]{1},Title="Проверить выгрузку каталога",Due=day.AddDays(-1),Assigned=true},
                new DashboardData.Row{Id="2",ProjectIds=new[]{2},Title="Согласовать страницы для презентации",Due=day,Authored=true},
                new DashboardData.Row{Id="3",ProjectIds=new[]{1},Title="Обновить макет главной",Due=day,Assigned=true},
                new DashboardData.Row{Id="4",ProjectIds=new[]{2},Title="Подготовить вопросы к встрече",Due=day.AddDays(2),Assigned=true},
                new DashboardData.Row{Id="5",ProjectIds=new[]{1},Title="Собрать референсы",Authored=true,Assigned=true},
                new DashboardData.Row{Id="6",ProjectIds=new[]{2},Title="Проверить смету и этапы",Due=day.AddDays(-2),Authored=true},
                new DashboardData.Row{Id="7",ProjectIds=new[]{1,2},Title="Менеджмент проекта",Due=day.AddDays(1),Management=true}
            });
            fetchStatus.Text="Пример · не данные из твоего WEEEK";
        };
        syncTimer.Tick+=delegate {if(expanded&&account!=null&&!showingDemo) Sync();};
        syncTimer.Start();
        FormClosed+=delegate {syncTimer.Dispose(); projectMenu.Dispose(); projects.Dispose(); token=null;};
    }
    void ToggleWorkspace() {
        expanded=!expanded;
        if(expanded) {
            compact=ClientSize;
            var area=Screen.FromControl(this).WorkingArea;
            ClientSize=new Size(Math.Min(area.Width-22,S(1035)),Math.Min(area.Height-42,S(437)));
            Location=new Point(Math.Max(area.Left,Math.Min(Left,area.Right-Width)),Math.Max(area.Top,Math.Min(Top,area.Bottom-Height)));
            ResizeDashboard();
            dash.Show();
            expand.Text="Свернуть рабочий стол";
            hint.SetToolTip(expand,"Скрыть правую панель. Таймер продолжит работу. Сочетание Ctrl+B.");
            if(account!=null&&!showingDemo) Sync();
            if(teamShowing) RefreshTeam();
        } else {
            if(dash.ContainsFocus) expand.Focus();
            dash.Hide();
            ClientSize=compact;
            expand.Text="Рабочий стол";
            hint.SetToolTip(expand,"Открыть задачи и таймеры команды WEEEK. Сочетание Ctrl+B.");
        }
        Invalidate();
    }
    protected override bool ProcessCmdKey(ref Message message,Keys keys) {
        if(keys!=(Keys.Control|Keys.B)) return base.ProcessCmdKey(ref message,keys);
        ToggleWorkspace();
        return true;
    }
    void AddDashboard(Control c,int x,int y,int w,int h) {c.SetBounds(x,y,w,h); dash.Controls.Add(c);}
    void ResizeDashboard() {
        if(compact.Width==0) return;
        dash.SetBounds(S(374),S(8),Math.Max(25,ClientSize.Width-S(386)),Math.Max(150,ClientSize.Height-S(16)));
        int available=Math.Max(S(485),dash.ClientSize.Width);
        categoryStrip.Width=available-S(25);
        taskSurface.Width=available-S(38);
        taskSurface.Height=Math.Max(S(55),dash.ClientSize.Height-taskSurface.Top-S(13));
        trackTask.Left=Math.Max(S(347),available-trackTask.Width-S(18));
        fetchStatus.Width=Math.Max(S(130),trackTask.Left-fetchStatus.Left-S(8));
        dash.AutoScrollMinSize=new Size(S(488),S(285));
        ResizeTeam(available);
        if(dash.Width>2&&dash.Height>2) using(var curve=GlassButton.Round(new RectangleF(0,0,dash.Width,dash.Height),S(20))) {var old=dash.Region;dash.Region=new Region(curve);if(old!=null) old.Dispose();}
    }
    void SelectGroup(int index) {
        selectedGroup=index;
        for(int i=0;i<lists.Length;i++){
            lists[i].Visible=i==index;
            chips[i].Selected=i==index; chips[i].Invalidate();
        }
        lists[index].BringToFront();
        UpdateTrackingButton();
        UpdateGroupHeader();
    }
    void UpdateGroupHeader() {
        if(teamShowing){deskSubtitle.Text="WEEEK  /  КОМАНДА";return;}
        deskSubtitle.Text="WEEEK  /  "+categories[selectedGroup].ToUpper(CultureInfo.CurrentCulture)
            +(lists[selectedGroup].Items.Count==0?"  ·  НЕТ ЗАДАЧ":"");
    }
    async void OpenConnection() {
        string candidate=key.Text.Trim();
        if(fetching) return;
        if(candidate.Length==0) {fetchStatus.Text="Вставь ключ WEEEK в поле."; key.Focus(); return;}
        if(candidate.IndexOfAny(new[]{'\r','\n',' ','\t'})>=0) {fetchStatus.Text="Нужен сам ключ, без пробелов и других строк."; key.Focus(); return;}
        key.Clear(); BeginFetch("Проверяю доступ к WEEEK…");
        try {
            var result=await Task.Run(()=>DashboardData.Login(candidate));
            if(IsDisposed) return;
            token=candidate; account=result;
            projects.Items.Clear();
            foreach(var p in result.Projects) projects.Items.Add(p);
            projects.Items.Add(new DashboardData.Project{Id=0,Name="Все доступные проекты"});
            connect.Text="Отключить";
            fetchStatus.Text="Выбери проект для синхронизации.";
        } catch(InvalidDataException e) {if(!IsDisposed) fetchStatus.Text=e.Message;}
        catch(Exception) {if(!IsDisposed) fetchStatus.Text="Не удалось прочитать профиль WEEEK.";}
        finally {if(!IsDisposed) EndFetch();}
    }
    async void TestNetwork() {
        if(fetching) return;
        BeginFetch("Проверяю сеть без ключа…");
        try {
            var result=await Task.Run(()=>DashboardData.CheckNetwork());
            if(!IsDisposed) fetchStatus.Text=result;
        } catch(Exception) {if(!IsDisposed) fetchStatus.Text="Не удалось проверить сеть.";}
        finally {if(!IsDisposed) EndFetch();}
    }
    void Disconnect() {
        token=null; account=null; showingDemo=false; loadedProject=null; connect.Text="Подключить";
        projects.Items.Clear(); ShowRows(new List<DashboardData.Row>()); EndFetch();
        fetchStatus.Text="Отключено от WEEEK.";
    }
    async void Sync() {
        var project=projects.SelectedItem as DashboardData.Project;
        if(fetching||account==null||project==null) return;
        showingDemo=false;
        string myKey=token, myId=account.UserId;
        if(loadedProject!=project.Id) ShowRows(new List<DashboardData.Row>());
        BeginFetch("Обновляю задачи…");
        try {
            bool partial=false;
            var rows=await Task.Run(()=>DashboardData.Load(myKey,myId,project.Id,out partial));
            if(IsDisposed) return;
            ShowRows(rows);
            loadedProject=project.Id;
            fetchStatus.Text=partial?"Показана часть задач. Выбери один проект.":"Обновлено в "+DateTime.Now.ToString("HH:mm")+" · задач: "+rows.Count;
        } catch(InvalidDataException e) {if(!IsDisposed) fetchStatus.Text=e.Message+(loadedProject==project.Id?" Показаны прежние данные.":"");}
        catch(Exception) {if(!IsDisposed) fetchStatus.Text="Не удалось обновить задачи."+(loadedProject==project.Id?" Показаны прежние данные.":"");}
        finally {if(!IsDisposed) EndFetch();}
    }
    void BeginFetch(string message){
        fetching=true; fetchStatus.Text=message;
        UpdateTrackingButton();
        connect.Enabled=key.Enabled=projects.Enabled=refresh.Enabled=preview.Enabled=network.Enabled=projectPicker.Enabled=false;
    }
    void EndFetch(){
        fetching=false; connect.Enabled=preview.Enabled=network.Enabled=true;
        UpdateTrackingButton();
        key.Enabled=account==null; projects.Enabled=account!=null; refresh.Enabled=account!=null&&projects.SelectedItem!=null; mcpProbe.Enabled=taskProbe.Enabled=account!=null; UpdateProjectPicker();
    }
    void UpdateProjectPicker() {
        var current=projects.SelectedItem as DashboardData.Project;
        projectPicker.Text=(current==null?"Проект WEEEK":current.Name)+"  ▾";
        projectPicker.Enabled=!fetching&&account!=null;
    }
    void ShowProjects() {
        if(fetching||account==null) return;
        while(projectMenu.Items.Count>0) {var old=projectMenu.Items[0];projectMenu.Items.RemoveAt(0);old.Dispose();}
        for(int i=0;i<projects.Items.Count;i++) {
            var p=projects.Items[i] as DashboardData.Project;
            if(p==null) continue;
            int index=i;
            var option=new ToolStripMenuItem(p.Name){Checked=projects.SelectedIndex==i,ForeColor=ink};
            option.Click+=delegate {projects.SelectedIndex=index;};
            projectMenu.Items.Add(option);
        }
        projectMenu.Show(projectPicker,new Point(0,projectPicker.Height+3));
    }
    void ShowRows(List<DashboardData.Row> rows) {
        rows.Sort((a,b)=>Nullable.Compare(a.Due,b.Due));
        var today=DateTime.Today;
        var selectedIds=new string[lists.Length];
        for(int i=0;i<lists.Length;i++){
            var list=lists[i];
            if(list.SelectedItems.Count==1) {
                var selected=list.SelectedItems[0].Tag as DashboardData.Row;
                if(selected!=null) selectedIds[i]=selected.Id;
            }
            list.BeginUpdate();
            list.Items.Clear();
        }
        var catalog=showingDemo?DashboardData.ExampleProjects:account==null?null:account.Projects;
        foreach(var row in rows) {
            if(row.IsMine) lists[row.Group(today)].Items.Add(RowItem(row,DashboardData.ProjectCaption(row,catalog)));
            if(row.Management) lists[ManagementGroup].Items.Add(RowItem(row,DashboardData.ProjectCaption(row,catalog)));
        }
        for(int i=0;i<lists.Length;i++){
            var list=lists[i];
            if(selectedIds[i]!=null) foreach(ListViewItem item in list.Items) {
                if(((DashboardData.Row)item.Tag).Id!=selectedIds[i]) continue;
                item.Selected=true;
                break;
            }
            chips[i].Text=categories[i]+" · "+list.Items.Count;
            list.EndUpdate();
        }
        UpdateGroupHeader();
        UpdateTrackingButton();
    }
    DashboardData.Row TrackingRow(out long id) {
        id=0;
        var list=lists[selectedGroup];
        if(trial||teamShowing||showingDemo||account==null||!loadedProject.HasValue||list==null||list.SelectedItems.Count!=1) return null;
        var row=list.SelectedItems[0].Tag as DashboardData.Row;
        return row!=null&&Int64.TryParse(row.Id,NumberStyles.None,CultureInfo.InvariantCulture,out id)&&id>0?row:null;
    }
    void UpdateTrackingButton() {
        long id;
        var row=TrackingRow(out id);
        trackTask.Enabled=!fetching&&row!=null;
        trackTask.Text=row!=null&&currentRemoteTask==id?"Стоп WEEEK":"Старт WEEEK";
    }
    async void ChangeSelectedTimer() {
        long id;
        var row=TrackingRow(out id);
        if(fetching||row==null) return;
        bool startTimer=currentRemoteTask!=id;
        if(startTimer&&currentRemoteTask>0) {
            fetchStatus.Text="Сначала остановите текущий таймер WEEEK.";
            return;
        }
        var activeAccount=account;
        string keyForRequest=token;
        remoteChanging=true;
        BeginFetch(startTimer?"Запускаю таймер WEEEK…":"Останавливаю таймер WEEEK…");
        try {
            var timer=await Task.Run(()=>DashboardData.ChangeTimer(keyForRequest,activeAccount.UserId,id,row.Title,startTimer));
            if(IsDisposed||account!=activeAccount) return;
            useRemote.Checked=true;
            ResetRemoteScope(timer);
            fetchStatus.Text=startTimer?"Таймер WEEEK запущен.":"Таймер WEEEK остановлен.";
        } catch(InvalidDataException ex) {
            if(!IsDisposed) fetchStatus.Text=ex.Message;
        } catch(Exception) {
            if(!IsDisposed) fetchStatus.Text="Не удалось подтвердить команду. Проверьте таймер перед повтором.";
        } finally {
            remoteChanging=false;
            if(!IsDisposed) {EndFetch(); RefreshRemote();}
        }
    }
    static ListViewItem RowItem(DashboardData.Row row,string project) {
        var item=new ListViewItem(row.Title){Tag=row};
        item.SubItems.Add(project);
        item.SubItems.Add(row.Due.HasValue?row.Due.Value.ToString("dd.MM.yyyy"):"Без срока");
        item.SubItems.Add(row.Authored?(row.Assigned?"Автор и исполнитель":"Автор"):(row.Assigned?"Исполнитель":"Без моей роли"));
        item.ToolTipText=row.Title+Environment.NewLine+"Проект: "+project+
            Environment.NewLine+"Дедлайн: "+item.SubItems[2].Text+Environment.NewLine+"Роль: "+item.SubItems[3].Text;
        return item;
    }

}
