using Clayzor.Lib.Entities.BProjects;
using Clayzor.Lib.Entities.Tree;
using Clayzor.Lib.Web.Controls.Services;
using Microsoft.AspNetCore.WebUtilities;
using System.Globalization;

namespace Kesco.App.Web.BProjects.Services;

/// <summary>Параметры одного окна. Parent определяет корни, parentId используется только при создании.</summary>
public sealed record ProjectEntry(int Clid, int Id, int Mode, string? Request, bool Items, bool Mvc,
    int[] Selected, string Search, bool Starts, ProjectArea Area, ProjectAction Action, int? ParentId, string Text)
{
    /// <summary>Корни, клиент и ограничения при переходе между формами.</summary>
    public string Address(string path,string key,int id)
    {
        var query = new Dictionary<string,string?> { ["clid"]=Clid.ToString(), [key]=id.ToString() };
        if (Area.Roots.Length>0) query.Add("rootids",string.Join(",",Area.Roots));
        if (Area.Organisations.Length>0) query.Add("orgList",string.Join(",",Area.Organisations));
        if (Area.Restricted) query.Add("orgMode",Area.Organisations.Length==0 ? "none" : Area.All ? "all" : "any");
        return QueryHelpers.AddQueryString(path,query);
    }

    /// <summary>Отклоняет неверные области, неявное создание и смешение протоколов.</summary>
    public static ProjectEntry Parse(Uri address,IConfiguration config,bool card=false)
    {
        var query=ClayPageQuery.Parse(address,"clid","id","idloc","rootids","root","parent","selectedids","selectedid",
            "search","howSearch","orgList","orgMode","return","returnFormat","requestId","returnOrigin","returnAck",
            "callbackUrl","callbackKey","control","mvc","parentId","new","copyID","text");
        string? Read(string key)=>query.TryGetValue(key,out var v)?v.ToString():null;
        static int Number(string? text)=>int.TryParse(text??"0",NumberStyles.None,CultureInfo.InvariantCulture,out var id)
            ? id : throw new FormatException("Неверный код или режим.");
        static int[] Scope(string? value)=>value==null?[]:BranchChoice.Codes(value) is { Length: >0 and <=1000 } ids
            ? ids : throw new FormatException("Не задана область поиска.");
        var id=Number(Read("id"));
        if (id==0) id=Number(Read("idloc"));
        var roots=Scope(Read("rootids")??Read("root")??Read("parent"));
        var orgs=Scope(Read("orgList"));
        var orgMode=Read("orgMode");
        if (orgMode is not (null or "any" or "all" or "none") ||
            orgMode!=null && (orgMode=="none")!=(orgs.Length==0))
            throw new FormatException("Неверное условие организаций.");
        var selected=BranchChoice.Codes(Read("selectedids")??Read("selectedid"));
        var request=Read("requestId");
        var mode=Number(Read("return"));
        var clay=request!=null || Read("returnOrigin")!=null || Read("returnAck")!=null;
        var mvc=new[]{"mvc","callbackUrl","callbackKey","control"}.Any(query.ContainsKey);
        if (mode>2 || Read("return") is not (null or "0" or "1" or "2") ||
            selected.Length>1000 || Read("selectedids")!=null && Read("selectedid")!=null ||
            Read("howSearch") is not (null or "0" or "1") ||
            Read("returnFormat") is not (null or "items" or "ids") || Read("returnFormat")!=null && !clay ||
            mode==0 && (mvc||clay) || clay && (mvc || !Guid.TryParseExact(request,"N",out _) ||
                Read("returnAck") is not (null or "1") ||
                !ClayReturnOrigins.Allows(address,Read("returnOrigin"),ClayReturnOrigins.For(config,"BProjects"))) ||
            mvc && (Read("mvc") is not ("1" or "4") || string.IsNullOrWhiteSpace(Read("control")) ||
                string.IsNullOrWhiteSpace(Read("callbackUrl"))))
            throw new FormatException("Некорректный запрос выбора проекта.");
        ProjectAction action=ProjectAction.Edit;
        int? parent=null;
        if (card)
        {
            if (Read("new") is not (null or "1") || mode==2 ||
                new[]{"id","idloc","new","copyID","parentId"}.Count(query.ContainsKey)!=1)
                throw new FormatException("Укажите один режим карточки.");
            if (Read("new")!=null || Read("parentId")!=null)
            {
                action=ProjectAction.Create;
                parent=Number(Read("parentId"));
                if (parent==0 && roots.Length>0) throw new FormatException("Верхний уровень недоступен.");
            }
            if (Read("copyID")!=null) { action=ProjectAction.Copy; id=Number(Read("copyID")); }
            if (action!=ProjectAction.Create && id<=0 || action!=ProjectAction.Edit && (mode!=0 || orgs.Length>0 || orgMode!=null))
                throw new FormatException("Неверные параметры проекта.");
        }
        return new(Number(Read("clid")),id,mode,request,Read("returnFormat")=="items",mvc,selected,
            Read("search")??"", Read("howSearch")=="1",new(roots,orgs,All:orgMode=="all",Filter:orgs.Length>0 || orgMode=="none"), action,parent,Read("text")??"");
    }
}
