using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Threading.Tasks;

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
            case WebExceptionStatus.NameResolutionFailure: return "Система не разрешила имя api.weeek.net (DNS).";
            case WebExceptionStatus.ProxyNameResolutionFailure: return "Система не разрешила имя сетевой прокси.";
            case WebExceptionStatus.TrustFailure:
            case WebExceptionStatus.SecureChannelFailure: return "Система не установил защищённое соединение с WEEEK (TLS).";
            case WebExceptionStatus.ConnectFailure: return "Система не смогла подключиться к api.weeek.net.";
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
