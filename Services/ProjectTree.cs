using System.Text.Json;
using Clayzor.Lib.Entities.BProjects;
using Clayzor.Lib.Web.Controls.Components.Tree.DataSources;
using Clayzor.Lib.Web.Controls.Components.Tree.Models;
using Clayzor.Lib.Web.Controls.Components.Tree.State;
using Dapper;

namespace Kesco.App.Web.BProjects.Services;

internal sealed class ProjectTree(ProjectDirectory data, int actor, ProjectEntry entry, ClayTreeState initial,
    Func<IReadOnlySet<string>?> expanded, Func<string> input, Func<Task> changed, CancellationToken lifetime,
    bool readOnly) : IClayTreeDataSource, IClayTreeStateStore
{
    internal ProjectArea Area = entry.Area;
    internal bool Starts = entry.Starts;
    internal readonly Dictionary<int,BusinessProject> Rows = [];
    internal int? Count;
    internal string Applied = "";
    internal bool Loading;
    internal int Revision;
    private bool _additionalRoots;
    private readonly SemaphoreSlim _writes = new(1,1);
    private string? _last;

    internal void Remember(IReadOnlySet<string> open,int? selected)
    {
        initial.ExpandedIds=[..open];
        initial.SelectedIds=selected.HasValue?[selected.Value.ToString()]:[];
    }

    internal void Expand(int id) => initial.ExpandedIds?.Add(id.ToString());

    internal static ClayTreeState Parse(string? state)
    {
        var result = new ClayTreeState { ExpandedIds = ["0"] };
        if (string.IsNullOrWhiteSpace(state)) return result;
        try
        {
            using var json = JsonDocument.Parse(state);
            var core = json.RootElement.GetProperty("core");
            HashSet<string> Ids(string key) => core.TryGetProperty(key, out var values)
                ? values.EnumerateArray().Select(x=>x.ToString()).Where(x=>int.TryParse(x,out var id) && id>=0).Take(1000).ToHashSet()
                : [];
            result.ExpandedIds = Ids("open");
            result.SelectedIds = Ids("selected").Take(1).ToHashSet();
        }
        catch (Exception ex) when (ex is KeyNotFoundException or JsonException or InvalidOperationException)
        { throw new FormatException("Не удалось восстановить состояние дерева."); }
        return result;
    }

    internal static string Encode(ClayTreeState state) => JsonSerializer.Serialize(new
        { core = new { open = state.ExpandedIds?.Order().ToArray() ?? [], selected = state.SelectedIds.ToArray() } });

    private static ClayTreeNode Root(bool open) => new()
    {
        Id="0",RawId=0,Text="Бизнес-проекты",HasChildren=true,IsExpanded=open,IsLoaded=open,
        HasMatchChildren=open, Left=0,Right=int.MaxValue
    };

    private ClayTreeNode Node(BusinessProject row, ClayTreeNode? parent, bool branch=false)
    {
        Rows[row.Id]=row;
        return new()
        {
            Id=row.Id.ToString(),RawId=row.Id,Text=row.Name,Parent=parent,ParentId=row.VisibleParent??0,
            Level=(parent?.Level??-1)+1,Left=row.L,Right=row.R,HasChildren=row.HasChildren,
            IsExpanded=branch,IsLoaded=branch,IsMatch=row.Match,HasMatchChildren=branch
        };
    }

    /// <inheritdoc />
    public async Task<ClayTreeLoadResult> LoadLevelAsync(ClayTreeLoadRequest request,CancellationToken ct=default)
    {
        if (lifetime.IsCancellationRequested) return new([]);
        if (request.Parent==null)
        {
            if (_additionalRoots) { _additionalRoots=false; return new([]); }
            Revision++;
            Loading=false;
            Count=null;
            Applied="";
            Rows.Clear();
            await changed();
            return new([Root(false)]);
        }
        var generation=Revision;
        using var link=CancellationTokenSource.CreateLinkedTokenSource(lifetime,ct);
        try
        {
            var rows=await data.Read(actor,Area,ProjectRead.Level,link.Token,(int)request.Parent.RawId!);
            if (generation!=Revision || link.IsCancellationRequested) return new([]);
            return new(rows.Select(x=>Node(x,request.Parent)).ToArray());
        }
        catch (OperationCanceledException) when (link.IsCancellationRequested) { return new([]); }
        catch (Microsoft.Data.SqlClient.SqlException) { return new([]); }
        catch (Exception ex) when (ex is FormatException or UnauthorizedAccessException) { return new([],ex.Message); }
    }

    /// <inheritdoc />
    public async Task<ClayTreeLoadResult> LoadFilteredAsync(string whereClause,DynamicParameters dp,int max,CancellationToken ct=default)
    {
        if (lifetime.IsCancellationRequested) return new([]);
        var generation=++Revision;
        var phrase=input();
        Loading=true;
        using var link=CancellationTokenSource.CreateLinkedTokenSource(lifetime,ct);
        try
        {
            var rows=await data.Read(actor,Area,ProjectRead.Filter,link.Token,phrase:phrase,starts:Starts,
                treeFilter:args=>{args.AddDynamicParams(dp);return whereClause;});
            if (generation!=Revision || link.IsCancellationRequested) return new([]);
            Applied=phrase;
            Count=rows.FirstOrDefault(x=>x.Match)?.Total??0;
            Rows.Clear();
            _additionalRoots=true;
            if (rows.Length==0) return new([]);
            var parents=rows.Select(x=>x.VisibleParent).ToHashSet();
            return new([Root(true),..rows.Select(x=>Node(x,null,parents.Contains(x.Id)))]);
        }
        catch (OperationCanceledException) when (link.IsCancellationRequested) { return new([]); }
        catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException or FormatException or UnauthorizedAccessException)
        {
            if (generation==Revision) { Rows.Clear(); Count=0; _additionalRoots=true; }
            return new([]);
        }
        finally { if (generation==Revision && !lifetime.IsCancellationRequested) { Loading=false; await changed(); } }
    }

    /// <inheritdoc />
    public Task<ClayTreeState?> LoadAsync(string treeId,CancellationToken ct=default) =>
        Task.FromResult<ClayTreeState?>(Count==null ? initial : null);

    /// <inheritdoc />
    public async Task SaveAsync(string treeId,ClayTreeState state,CancellationToken ct=default)
    {
        if (readOnly || entry.Mode!=0 || entry.Id!=0 || entry.Selected.Length!=0 || entry.Area.Roots.Length!=0 ||
            Area.Restricted || Count!=null || Loading || lifetime.IsCancellationRequested || expanded() is not { } open) return;
        state.ExpandedIds=[..open];
        var value=Encode(state);
        await _writes.WaitAsync(ct);
        try
        {
            if (lifetime.IsCancellationRequested || value==_last) return;
            await data.SaveState(actor,entry.Clid,value);
            _last=value;
        }
        finally { _writes.Release(); }
    }
}
