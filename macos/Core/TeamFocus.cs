using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;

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
