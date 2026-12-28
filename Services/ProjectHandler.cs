using Clayzor.Lib.DALC;
using Clayzor.Lib.Entities.Inventory;
using Clayzor.Lib.Entities.Tree;
using Clayzor.Lib.Entities.BProjects;
using Clayzor.Lib.Web.Controls.Components.Tree.Models;
using Microsoft.Extensions.Caching.Memory;
using System.Net;
using System.Text.Json;

namespace Kesco.App.Web.BProjects.Services;

internal static class ProjectHandler
{
    private sealed record Scope(int Actor,string Control,ProjectEntry Entry);

    internal static async Task<IResult> Handle(HttpContext context,ProjectDirectory data,
        [FromKeyedServices("DS_user")] DbManager users, IMemoryCache cache,IConfiguration config,CancellationToken ct)
    {
        var request=context.Request;
        context.Response.Headers.CacheControl="no-store";
        if(context.User.Identity?.IsAuthenticated!=true) return Results.Unauthorized();
        try
        {
            var user=await Employee.GetCurrentAsync(users,context.User.Identity.Name,ct);
            if(user is not {Id:>0}) return Results.StatusCode(403);
            var form=request.HasFormContentType?await request.ReadFormAsync(ct):null;
            string? Get(string name)
            {
                var value=request.Query[name];
                if(form?.ContainsKey(name)==true)
                {
                    if(value.Count!=0) throw new FormatException();
                    value=form[name];
                }
                return value.Count switch { 0=>null,1=>value.ToString(),_=>throw new FormatException() };
            }
            var key=Get("idpage");
            string? Field(string name) => Get(name) is { Length: >0 } value ? value : null;
            bool SameCodes(string name, int[] expected) => Get(name) is not string raw ||
                BranchChoice.Codes(raw).SequenceEqual(expected);
            var control=Get("ctrlid")??"tvProject";
            if(control!="tvProject") return Results.BadRequest();
            var actor=user.Id;
            var type=Get("type");
            ProjectEntry entry;
            if(key==null)
            {
                if(type=="save_state") return Results.StatusCode(403);
                var fields = new[]{"clid","id","idloc","rootids","root","parent","selectedid","selectedids",
                    "orgList","orgMode","return","search","howSearch","returnFormat","requestId","returnOrigin","returnAck","mvc","control","callbackKey","callbackUrl"};
                var uri=new Uri($"{request.Scheme}://{request.Host}/"+QueryString.Create(
                    fields.Select(k=>new KeyValuePair<string,string?>(k,k is "rootids" or "selectedids" or "return" ? Field(k) : Get(k))).Where(pair=>pair.Value!=null)));
                entry=ProjectEntry.Parse(uri,config);
                key=Guid.NewGuid().ToString("N");
                cache.Set("bp:"+key,new Scope(actor,control,entry),TimeSpan.FromMinutes(20));
            }
            else
            {
                if(!Guid.TryParseExact(key,"N",out _) || !cache.TryGetValue<Scope>("bp:"+key,out var owner) ||
                    owner==null || owner.Actor!=actor || owner.Control!=control) return Results.StatusCode(403);
                entry=owner.Entry;
                if (!SameCodes("rootids",entry.Area.Roots) || !SameCodes("root",entry.Area.Roots) ||
                    !SameCodes("parent",entry.Area.Roots) || !SameCodes("orgList",entry.Area.Organisations) ||
                    !SameCodes("selectedid",entry.Selected) || !SameCodes("selectedids",entry.Selected) ||
                    Get("return") is string mode && (mode.Length==0?"0":mode)!=entry.Mode.ToString() ||
                    Field("orgMode") is string org && org!=(entry.Area.Organisations.Length==0 ?
                        entry.Area.Restricted?"none":null : entry.Area.All?"all":"any") ||
                    Field("howSearch") is string how && how!=(entry.Starts?"1":"0"))
                    return Results.BadRequest();
                if(Get("clid") is string client && client!=entry.Clid.ToString()) return Results.BadRequest();
            }
            context.Response.Headers["X-Project-Page"]=key;
            await data.Rights(actor,ct);
            if(type=="save_state")
            {
                if(!HttpMethods.IsPost(request.Method) || Get("ParamName")!="BProjectTreeState" ||
                    entry.Mode!=0 || entry.Area.Roots.Length>0 || entry.Area.Restricted || entry.Id!=0 ||
                    entry.Selected.Length!=0 || form?["state"].Count!=1 || form["state"].ToString().Length>32000 ||
                    request.Headers.Origin.ToString()!=$"{request.Scheme}://{request.Host}" ||
                    config.GetValue<bool>("BProjects:ReadOnlySettings")) return Results.StatusCode(403);
                var saved=ProjectTree.Parse(form["state"].ToString());
                var keys=saved.ExpandedIds!.Concat(saved.SelectedIds).Select(int.Parse).Where(x=>x!=0).Distinct().ToArray();
                await data.Read(actor,entry.Area,ProjectRead.Selected,ct,ids:keys);
                await data.SaveState(actor,entry.Clid,ProjectTree.Encode(saved));
                return Results.Text("");
            }
            var node=Get("nodeid") is null or "" or "#" ? 0 : int.Parse(Get("nodeid")!);
            if(node<0 || Get("ParamName") is not (null or "BProjectTreeState")) return Results.BadRequest();
            if (Field("returnCondition")!=null || Get("where")!=null || Get("sql")!=null)
                return Results.BadRequest();
            var phrases=new[]{Get("searchText"),Get("search"),Get("text")}.OfType<string>().Distinct().ToArray();
            if (phrases.Length>1) return Results.BadRequest();
            var phrase=phrases.FirstOrDefault()??entry.Search;
            var filter=Get("searchParam")=="filter" || phrase.Length>0;
            if(filter && string.IsNullOrWhiteSpace(phrase)) return Results.BadRequest();
            var ids=Get("loadId") is {Length:>0} load && load!="0"?BranchChoice.Codes(load):
                entry.Id>0?[entry.Id]:entry.Selected;
            var selectedIds=ids;
            var state=new ClayTreeState {ExpandedIds=["0"]};
            if(!filter && ids.Length==0 && node==0 && entry.Area.Roots.Length==0 && Get("stateLoad") is "1" or "true")
            {
                state=ProjectTree.Parse(await data.State(actor,entry.Clid,ct));
                selectedIds=state.SelectedIds.Select(int.Parse).ToArray();
                ids=state.ExpandedIds!.Concat(state.SelectedIds).Select(int.Parse).Where(x=>x>0).Distinct().ToArray();
            }
            var rows=filter?await data.Read(actor,entry.Area,ProjectRead.Filter,ct,phrase:phrase,starts:entry.Starts):
                node==0 && (ids.Length>0 || entry.Area.Roots.Length>0)?await data.Read(actor,entry.Area,ProjectRead.Reopen,ct,
                    ids:ids.Concat(entry.Area.Roots).Distinct().ToArray()):
                await data.Read(actor,entry.Area,ProjectRead.Level,ct,node);
            BusinessProject? parent=null;
            if(node>0) parent=(await data.Read(actor,entry.Area,ProjectRead.Selected,ct,ids:[node])).Single();
            if (!filter && node==0 && !ids.All(k=>rows.Any(x=>x.Id==k))) return Results.BadRequest();
            var lookup=rows.ToLookup(x=>x.VisibleParent??0);
            object Render(BusinessProject? row,int depth)
            {
                if(depth>100) throw new FormatException();
                var id=row?.Id??0;
                var name=row?.Name??"Бизнес-проекты";
                var children=lookup[id].Select(x=>Render(x,depth+1)).ToArray();
                var opened=id==0 || children.Length>0 || state.ExpandedIds!.Contains(id.ToString());
                var leaf=row is { HasChildren:false };
                var selected=id>0 && selectedIds.Contains(id);
                var prefix=entry.Mode==1 && id>0 && (!filter || row!.Match)
                    ? $"<button type=\"button\" title=\"Выбрать значение\" onclick=\"v4_returnValue({id},{WebUtility.HtmlEncode(JsonSerializer.Serialize(name))})\">←</button>" : "";
                return new {id=id.ToString(), text=prefix+WebUtility.HtmlEncode(name), status=(string?)null,
                    state=new { opened, selected, loaded=opened || leaf },children,type=leaf?"file":"folder",
                    li_attr=new {parentId=id==0?"#":(row!.VisibleParent??0).ToString(),text=name,status="0"}};
            }
            return Results.Json(node==0 && entry.Area.Roots.Length>0?lookup[0].Select(x=>Render(x,0)).ToArray():Render(parent,0),
                contentType:"text/json");
        }
        catch (Exception ex) when(ex is FormatException or OverflowException or ArgumentException) { return Results.BadRequest(); }
        catch (UnauthorizedAccessException) { return Results.StatusCode(403); }
        catch (Microsoft.Data.SqlClient.SqlException) { return Results.StatusCode(500); }
    }
}
