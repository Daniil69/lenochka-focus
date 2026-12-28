using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

sealed partial class McpProbe
{
    static readonly Regex FieldName=new Regex(@"\A[a-zA-Z_][a-zA-Z0-9_-]{0,48}\z",RegexOptions.CultureInvariant);
    static readonly Regex TimerField=new Regex("timer|running|elapsed|started|duration|tracked|time.?entr|time.?track|session|workload|spent|is.?active",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    static readonly Regex TextMarker=new Regex(@"(?:^|\n)\s*[-*]?\s*(timer|active timer|is running|time entries|таймер|активный таймер|учёт времени)\s*[:=]",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    internal static string InspectSelected(string key,long id){
        var m=new McpProbe(key);
        var report=new StringBuilder("Проверка активного таймера · выбранная задача").AppendLine();
        report.AppendLine("Без названия, ID, описания и ключа.").AppendLine();
        try {
            var raw=DashboardData.ReadOne(key,id);
            report.AppendLine("REST get task:");
            m.AppendShape(report,raw);
        } catch(InvalidDataException ex){report.AppendLine("REST: "+ex.Message);}
        catch(Exception ex){report.AppendLine("REST: "+ex.GetType().Name+".");}
        try{
            m.OpenSession();
            m.InspectTools(report,id);
        }catch(InvalidDataException ex){report.AppendLine().AppendLine(m.ReportFailure(ex.Message));}
        catch(Exception ex){report.AppendLine().AppendLine(m.ReportFailure("Тип ошибки: "+ex.GetType().Name+"."));}
        return report.ToString();
    }
    void InspectTools(StringBuilder report,long id) {
        report.AppendLine().AppendLine("MCP "+version+":");
        string cursor=null;
        object get=null,find=null;
        var seen=new HashSet<string>();
        for(int p=0;p<10;p++){
            var pars=cursor==null?new Dictionary<string,object>():new Dictionary<string,object>{{"cursor",cursor}};
            var payload=Send("tools/list",pars,false);
            var records=At(payload,"tools") as object[];
            if(records==null)throw new InvalidDataException("MCP не вернул список инструментов.");
            foreach(var tool in records){
                var name=AsText(At(tool,"name"));
                if(name=="get_task")get=tool;
                if(name=="find_tasks")find=tool;
            }
            cursor=AsText(At(payload,"nextCursor"));
            if((get!=null&&find!=null)||String.IsNullOrEmpty(cursor)||cursor.Length>1024||!seen.Add(cursor))break;
        }
        var findSchema=At(find,"inputSchema");
        var getSchema=At(get,"inputSchema");
        report.AppendLine("find_tasks: параметры "+Fields(findSchema));
        report.AppendLine("get_task: параметры "+Fields(getSchema));
        var args=BuildTaskArgs(getSchema,id);
        if(args==null){
            report.AppendLine("get_task не вызван: схема не подтверждает, как передать один ID.");
            return;
        }
        var result=Send("tools/call",new Dictionary<string,object>{{"name","get_task"},{"arguments",args}},false);
        if(object.Equals(At(result,"isError"),true)){
            report.AppendLine("get_task сообщил об ошибке; содержимое ответа не экспортировано.");
            return;
        }
        report.AppendLine("get_task:");
        AppendShape(report,result);
    }
    static string Fields(object schema){
        var d=At(schema,"properties") as IDictionary<string,object>;
        if(d==null)return "не перечислены";
        var fields=new List<string>();
        foreach(var name in d.Keys)if(FieldName.IsMatch(name)&&fields.Count<45)fields.Add(name);
        fields.Sort(StringComparer.Ordinal);
        return fields.Count==0?"нет":String.Join(", ",fields.ToArray());
    }
    static Dictionary<string,object> BuildTaskArgs(object schema,long id){
        if(id<=0)return null;
        var props=At(schema,"properties") as IDictionary<string,object>;
        if(props==null)return null;
        var required=At(schema,"required") as object[]??new object[0];
        foreach(var name in new[]{"id","task_id","taskId","taskID","task_ids","taskIds"}){
            object spec;
            if(!props.TryGetValue(name,out spec))continue;
            bool extra=false;
            foreach(var other in required)if(AsText(other)!=name){extra=true;break;}
            if(extra)continue;
            string type=AsText(At(spec,"type"));
            object value;
            if(type=="string")value=id.ToString(CultureInfo.InvariantCulture);
            else if(type=="integer"||type=="number")value=id;
            else if(type=="array"){
                string element=AsText(At(At(spec,"items"),"type"));
                if(element=="string")value=new[]{id.ToString(CultureInfo.InvariantCulture)};
                else if(element=="integer"||element=="number")value=new[]{id};
                else continue;
            }else continue;
            return new Dictionary<string,object>{{name,value}};
        }
        return null;
    }
    void AppendShape(StringBuilder report,object payload){
        var matches=new SortedSet<string>(StringComparer.Ordinal);
        var structured=At(payload,"structuredContent");
        if(structured!=null)ScanShape(structured,"structured",false,0,matches);
        var blocks=At(payload,"content") as object[];
        int parsedBlocks=0, textBlocks=0;
        if(blocks!=null){
            foreach(var b in blocks){
                string raw=AsText(At(b,"text"));
                if(raw.Length==0)continue;
                textBlocks++;
                if(raw.Length>MaxBody)continue;
                raw=raw.Trim();
                if(raw.StartsWith("```",StringComparison.Ordinal)&&raw.EndsWith("```",StringComparison.Ordinal)){
                    int nl=raw.IndexOf('\n');
                    if(nl>=0&&nl+1<raw.Length-3)raw=raw.Substring(nl+1,raw.Length-nl-4).Trim();
                }
                if(raw.StartsWith("{",StringComparison.Ordinal)||raw.StartsWith("[",StringComparison.Ordinal)){
                    try{var obj=json.DeserializeObject(raw);ScanShape(obj,"json",false,0,matches);parsedBlocks++;}
                    catch(ArgumentException){}
                    catch(InvalidOperationException){}
                } else if(TextMarker.IsMatch(raw)){
                    matches.Add("текст: встретилась подпись, связанная с таймером (без значения)");
                }
            }
        }else ScanShape(payload,"json",false,0,matches);
        if(textBlocks>0)report.AppendLine("Текстовых блоков: "+textBlocks+"; распознано как JSON: "+parsedBlocks+".");
        if(matches.Count==0)report.AppendLine("Полей или подписей таймера в прочитанном формате не обнаружено.");
        else foreach(var entry in matches) report.AppendLine(entry);
    }
    static void ScanShape(object node,string path,bool inherited,int depth,SortedSet<string> matches){
        if(depth>8||matches.Count>=70)return;
        var d=node as IDictionary<string,object>;
        if(d!=null){
            foreach(var kv in d){
                if(!FieldName.IsMatch(kv.Key))continue;
                bool relevant=inherited||TimerField.IsMatch(kv.Key);
                var value=kv.Value;
                string branch=path+"."+kv.Key;
                if(relevant){
                    string type=value==null?"null":value is bool?("bool:"+(object.Equals(value,true)?"true":"false")):
                        value is string?"string":value is object[]?"array":value is IDictionary<string,object>?"object":"number";
                    matches.Add(branch+" · "+type);
                    if(matches.Count>=70)return;
                }
                ScanShape(value,branch,relevant,depth+1,matches);
            }
            return;
        }
        var ar=node as object[];
        if(ar!=null)for(int i=0;i<Math.Min(3,ar.Length);i++)ScanShape(ar[i],path+"[]",inherited,depth+1,matches);
    }
    internal static int InspectSelfTest(){
        var m=new McpProbe("");
        var o=m.json.DeserializeObject("{\"properties\":{\"task_id\":{\"type\":\"integer\"}},\"required\":[\"task_id\"]}");
        var a=BuildTaskArgs(o,42);
        var report=new StringBuilder();
        m.AppendShape(report,m.json.DeserializeObject("{\"task\":{\"id\":42,\"title\":\"privateTitle\",\"timer\":{\"startedAt\":\"privateValue\",\"running\":true},\"timeEntries\":[]}}"));
        string text=report.ToString();
        return a!=null&&object.Equals(a["task_id"],42L)&&text.Contains("timer.startedAt · string")
            &&text.Contains("timer.running · bool:true")&&!text.Contains("privateTitle")&&!text.Contains("privateValue")?0:40;
    }
}

sealed partial class FocusWindow
{
    async void InspectTaskTimer(){
        if(fetching||account==null||String.IsNullOrEmpty(token))return;
        if(lists[selectedGroup].SelectedItems.Count!=1){
            fetchStatus.Text="Выбери в списке ту задачу, таймер которой запущен.";
            return;
        }
        var row=lists[selectedGroup].SelectedItems[0].Tag as DashboardData.Row;
        long id;
        if(row==null||!Int64.TryParse(row.Id,NumberStyles.None,CultureInfo.InvariantCulture,out id)||id<=0){
            fetchStatus.Text="Не удалось определить ID выбранной задачи.";
            return;
        }
        if(!loadedProject.HasValue){fetchStatus.Text="Выбери реальную задачу после загрузки проекта, не пример.";return;}
        string keyForRequest=token;
        string report;
        BeginFetch("Проверяю поля таймера выбранной задачи…");
        try {
            report=await Task.Run(()=>McpProbe.InspectSelected(keyForRequest,id));
            if(IsDisposed)return;
            fetchStatus.Text="Отчёт по полям выбранной задачи готов.";
        }catch(Exception){
            if(IsDisposed)return;
            report="Не получилось собрать отчёт. Ключ и данные задачи не включены.";
            fetchStatus.Text=report;
        }finally{if(!IsDisposed)EndFetch();}
        if(!IsDisposed)ShowMcpReport(report);
    }
}
