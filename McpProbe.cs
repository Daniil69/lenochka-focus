using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

sealed partial class McpProbe
{
    const string OfficialEndpoint="https://mcp.weeek.net/";
    const int MaxBody=524288;
    static readonly Regex ToolName=new Regex(@"\A[a-zA-Z0-9_.\-/]{1,128}\z",RegexOptions.CultureInvariant);
    static readonly Regex Related=new Regex("timer|timesheet|time.?entr|time.?track|work.?session|in.?progress|active.?task|current.?task|таймер|сесси",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    readonly JavaScriptSerializer json=new JavaScriptSerializer {MaxJsonLength=MaxBody,RecursionLimit=50};
    readonly string token;
    string session,version;
    int serial;
    string stage="initialize", phase="подготовка", wire="";
    int http;
    McpProbe(string key){token=key;}
    internal static string Run(string key) {
        var client=new McpProbe(key);
        try {return client.Catalog();}
        catch(InvalidDataException ex){throw new InvalidDataException(client.ReportFailure(ex.Message));}
        catch(Exception ex){throw new InvalidDataException(client.ReportFailure("Тип ошибки: "+ex.GetType().Name+"."));}
    }
    string ReportFailure(string reason) {
        string nl=Environment.NewLine;
        return "Проверка MCP WEEEK · диагностика 3"+nl+"Шаг: "+stage+" / "+phase+
            (http==0?"":nl+"HTTP: "+http.ToString(CultureInfo.InvariantCulture))+
            (wire.Length==0?"":nl+"Формат: "+wire)+nl+reason;
    }
    static object At(object obj,string field){
        var d=obj as IDictionary<string,object>; object value;
        return d!=null&&d.TryGetValue(field,out value)?value:null;
    }
    static string AsText(object v){return v as string??"";}
    void OpenSession(){
        object init;
        try {init=Initialize("2025-11-25");}
        catch(InvalidDataException) {
            if(http!=400 && http!=422) throw;
            session=null;version=null;
            init=Initialize("2025-03-26");
        }
        version=AsText(At(init,"protocolVersion"));
        if(version!="2025-11-25"&&version!="2025-06-18"&&version!="2025-03-26")
            throw new InvalidDataException("MCP предложил версию протокола, которую эта проверка не поддерживает.");
        Send("notifications/initialized",null,true);
    }
    string Catalog(){
        OpenSession();
        var names=new SortedSet<string>(StringComparer.Ordinal);
        var relevant=new SortedSet<string>(StringComparer.Ordinal);
        var cursors=new HashSet<string>();
        string cursor=null;
        bool partial=false;
        for(int p=0;p<10;p++){
            var pars=cursor==null?new Dictionary<string,object>():new Dictionary<string,object>{{"cursor",cursor}};
            var payload=Send("tools/list",pars,false);
            var tools=At(payload,"tools") as object[];
            if(tools==null) throw new InvalidDataException("MCP не вернул список инструментов.");
            foreach(var tool in tools){
                var name=AsText(At(tool,"name"));
                if(!ToolName.IsMatch(name)||(!String.IsNullOrEmpty(token)&&name.IndexOf(token,StringComparison.Ordinal)>=0)) continue;
                names.Add(name);
                if(Related.IsMatch(name)||Related.IsMatch(AsText(At(tool,"description")))) relevant.Add(name);
            }
            cursor=AsText(At(payload,"nextCursor"));
            if(String.IsNullOrEmpty(cursor)) {partial=false;break;}
            partial=true;
            if(cursor.Length>1024||!cursors.Add(cursor)) break;
        }
        var report=new StringBuilder("WEEEK MCP · tools/list\r\n");
        report.Append("Версия: ").Append(version).Append("\r\nИнструментов: ").Append(names.Count);
        if(partial) report.Append(" (частичный список)");
        report.Append("\r\n\r\nВозможные инструменты для таймера:\r\n");
        if(relevant.Count==0) report.Append("Нет явных совпадений по названиям и описаниям.\r\n");
        else foreach(var name in relevant) report.Append(name).Append("\r\n");
        report.Append("\r\nВсе доступные имена:\r\n");
        foreach(var name in names) {if(report.Length>18000){report.Append("…\r\n");break;}report.Append(name).Append("\r\n");}
        return report.ToString();
    }
    object Initialize(string offered) {
        return Send("initialize",new Dictionary<string,object>{
            {"protocolVersion",offered},{"capabilities",new Dictionary<string,object>()},
            {"clientInfo",new Dictionary<string,object>{{"name","Lenochka Focus"},{"version","1.2"}}}
        },false);
    }
    object Send(string method,Dictionary<string,object> args,bool notification){
        stage=method;phase="подготовка запроса";wire="";http=0;
        int id=++serial;
        var packet=new Dictionary<string,object>{{"jsonrpc","2.0"},{"method",method}};
        if(!notification) packet.Add("id",id);
        if(args!=null) packet.Add("params",args);
        byte[] body=Encoding.UTF8.GetBytes(json.Serialize(packet));
        var request=(HttpWebRequest)WebRequest.Create(OfficialEndpoint);
        request.Method="POST"; request.AllowAutoRedirect=false;
        request.ContentType="application/json"; request.Accept="application/json, text/event-stream";
        request.Timeout=13000; request.ReadWriteTimeout=11000;
        request.AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate;
        request.ContentLength=body.Length; request.UserAgent="LenochkaFocus-McpCheck/1.0";
        request.Headers["Authorization"]="Bearer "+token;
        if(!String.IsNullOrEmpty(version)) request.Headers["MCP-Protocol-Version"]=version;
        if(!String.IsNullOrEmpty(session)) request.Headers["Mcp-Session-Id"]=session;
        try{
            phase="отправка";
            using(var output=request.GetRequestStream()) output.Write(body,0,body.Length);
            phase="ожидание ответа";
            using(var response=(HttpWebResponse)request.GetResponse()){
                int code=(int)response.StatusCode; http=code;
                string content=response.ContentType??"";
                bool events=content.StartsWith("text/event-stream",StringComparison.OrdinalIgnoreCase);
                wire=events?"SSE":content.IndexOf("json",StringComparison.OrdinalIgnoreCase)>=0?"JSON":content.Length==0?"не указан":"другой";
                phase="заголовки";
                if(code>=300) throw new InvalidDataException("MCP ответил HTTP "+code+" на "+method+".");
                if(method=="initialize"){
                    session=response.Headers["Mcp-Session-Id"];
                    if(session!=null && (session.Length>1024||Regex.IsMatch(session,"[^\\x21-\\x7e]")))
                        throw new InvalidDataException("MCP вернул неверный идентификатор сессии.");
                }
                if(notification) return null;
                using(var rd=new StreamReader(response.GetResponseStream(),Encoding.UTF8)){
                    phase="чтение ответа";
                    var reply=ReadReply(rd,events,id);
                    phase="разбор результата";
                    var error=At(reply,"error");
                    if(error!=null){
                        int n;
                        string value=Convert.ToString(At(error,"code"),CultureInfo.InvariantCulture);
                        string detail=Int32.TryParse(value,out n)?" ("+n.ToString(CultureInfo.InvariantCulture)+")":"";
                        throw new InvalidDataException("MCP отклонил "+method+detail+".");
                    }
                    var result=At(reply,"result");
                    if(result==null) throw new InvalidDataException("MCP не вернул результат для "+method+".");
                    return result;
                }
            }
        } catch(WebException e){
            using(var reply=e.Response as HttpWebResponse){
                if(reply==null) throw new InvalidDataException("Нет связи с MCP ("+e.Status+").");
                int code=(int)reply.StatusCode; http=code;
                if(code==401||code==403) throw new InvalidDataException("MCP не принял ключ или доступ для этого пространства (HTTP "+code+").");
                throw new InvalidDataException("MCP ответил HTTP "+code+" на "+method+".");
            }
        }
    }
    static bool IsId(object reply,int expected) {
        return String.Equals(Convert.ToString(At(reply,"id"),CultureInfo.InvariantCulture),
                             expected.ToString(CultureInfo.InvariantCulture),StringComparison.Ordinal);
    }
    object SelectReply(string body,int expected) {
        object item;
        try {item=json.DeserializeObject(body);}
        catch(ArgumentException) {throw new InvalidDataException("Сервер прислал ответ, который не читается как JSON.");}
        catch(InvalidOperationException) {throw new InvalidDataException("Структура JSON в ответе MCP не поддерживается.");}
        var many=item as object[];
        if(many!=null) {
            foreach(var entry in many) if(IsId(entry,expected)) return entry;
            foreach(var entry in many) if(At(entry,"id")==null&&At(entry,"error")!=null) return entry;
            return null;
        }
        return IsId(item,expected)||(At(item,"id")==null&&At(item,"error")!=null)?item:null;
    }
    object ReadReply(TextReader reader,bool events,int expected){
        int consumed=0;
        var line=new StringBuilder(); var message=new StringBuilder();
        while(true){
            int c=reader.Read();
            if(c>=0&&++consumed>MaxBody) throw new InvalidDataException("Ответ MCP слишком большой.");
            if(!events){
                if(c>=0){message.Append((char)c);continue;}
                if(message.Length==0) throw new InvalidDataException("Сервер вернул пустой ответ.");
                string body=message.ToString();
                int start=0;
                while(start<body.Length&&Char.IsWhiteSpace(body[start])) start++;
                string prefix=body.Substring(start);
                if(prefix.StartsWith("data:",StringComparison.Ordinal)||prefix.StartsWith("event:",StringComparison.Ordinal)||prefix.StartsWith(":",StringComparison.Ordinal))
                    return ReadReply(new StringReader(prefix),true,expected);
                var parsed=SelectReply(body,expected);
                if(parsed!=null) return parsed;
                break;
            }
            if(c>=0&&c!='\n'){if(c!='\r')line.Append((char)c);continue;}
            if(line.Length==0||c<0){
                if(message.Length>0){
                    var parsed=SelectReply(message.ToString(),expected);
                    if(parsed!=null) return parsed;
                    message.Length=0;
                }
            }else{
                string datum=line.ToString();
                if(datum.StartsWith("data:",StringComparison.Ordinal)) {
                    // SSE permits exactly one optional space after the colon.
                    int valueStart=datum.Length>5&&datum[5]==' '?6:5;
                    message.AppendLine(datum.Substring(valueStart));
                }
            }
            line.Length=0;
            if(c<0) break;
        }
        throw new InvalidDataException("MCP не вернул ожидаемый ответ.");
    }
    internal static int SelfTest(){
        var m=new McpProbe("");
        var simple=m.ReadReply(new StringReader("{\"jsonrpc\":\"2.0\",\"id\":2,\"result\":{\"tools\":[]}}"),false,2);
        var eventReply=m.ReadReply(new StringReader(": ping\r\n\r\ndata: {\"id\":99,\"result\":{}}\r\n\r\ndata: {\"id\":4,\r\ndata: \"result\":{\"tools\":[{\"name\":\"get_active_timer\"}]}}\r\n\r\n"),true,4);
        var chosen=(At(At(eventReply,"result"),"tools") as object[])[0];
        var batch=m.ReadReply(new StringReader("[{\"id\":7},{\"id\":8,\"result\":{\"tools\":[]}}]"),false,8);
        var forcedEvents=m.ReadReply(new StringReader("data: {\"id\":10,\"result\":{\"tools\":[]}}\n\n"),false,10);
        var rpcError=m.ReadReply(new StringReader("{\"id\":null,\"error\":{\"code\":-32602}}"),false,11);
        bool malformed=false;
        try{m.ReadReply(new StringReader("<html>challenge</html>"),false,5);}
        catch(InvalidDataException ex){malformed=ex.Message.Contains("JSON");}
        if(batch==null||forcedEvents==null||At(rpcError,"error")==null||!malformed)return 31;

        return (At(At(simple,"result"),"tools") as object[]).Length==0&&Related.IsMatch(AsText(At(chosen,"name")))&&
            !ToolName.IsMatch("token\r\nvalue")&&ToolName.IsMatch("get_active_timer")?0:30;
    }
}

sealed partial class FocusWindow
{
    async void ReadMcpCatalog(){
        if(fetching||account==null||String.IsNullOrEmpty(token))return;
        var accessKey=token;
        BeginFetch("Проверяю список инструментов MCP…");
        string report;
        try{
            report=await Task.Run(()=>McpProbe.Run(accessKey));
            if(IsDisposed)return;
            fetchStatus.Text="Список инструментов MCP получен.";
        } catch(InvalidDataException ex){
            if(IsDisposed)return;
            report=ex.Message;fetchStatus.Text="Проверка MCP не завершилась. Подробности в отчёте.";
        } catch(Exception){
            if(IsDisposed)return;
            report="Не удалось прочитать ответ MCP. Ключ в отчёт не включён.";
            fetchStatus.Text=report;
        } finally {if(!IsDisposed) EndFetch();}
        if(!IsDisposed) ShowMcpReport(report);
    }
    void ShowMcpReport(string report){
        using(var dialog=new Form{Text="Проверка MCP WEEEK",ClientSize=new Size(520,360),StartPosition=FormStartPosition.CenterParent,
            MinimizeBox=false,MaximizeBox=false,FormBorderStyle=FormBorderStyle.FixedDialog,BackColor=Color.FromArgb(251,240,251)}){
            var box=new TextBox{Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,Text=report,WordWrap=true,
                Font=new Font("Segoe UI",10f),BackColor=Color.White,ForeColor=ink};
            var copy=new GlassButton{Text="Скопировать отчёт",Primary=true,Font=new Font("Segoe UI",10f)};
            var close=new GlassButton{Text="Закрыть",Font=new Font("Segoe UI",10f)};
            box.SetBounds(14,32,492,268);copy.SetBounds(14,312,175,34);close.SetBounds(392,312,114,34);
            var caption=new Label{Text="Только служебный отчёт: без ключа и без задач.",ForeColor=muted};
            caption.SetBounds(14,12,490,19);
            dialog.Controls.AddRange(new Control[]{caption,box,copy,close});
            copy.Click+=delegate {try{Clipboard.SetText(report);copy.Text="Скопировано";}catch(System.Runtime.InteropServices.ExternalException){box.Focus();box.SelectAll();}};
            close.Click+=delegate {dialog.Close();};
            dialog.ShowDialog(this);
        }
    }
}
