using System.ServiceModel;
using Clayzor.Lib.DALC;
using Clayzor.Lib.Entities.BProjects;
using Clayzor.Lib.Entities.Inventory;

namespace Kesco.App.Web.BProjects.Services;

/// <summary>Совместимость с ASMX V4.</summary>
[ServiceContract(Name="srv",Namespace="http://tempuri.org/")]
public interface IProjectSoap
{
    /// <summary>Имя проекта, если он доступен.</summary>
    [OperationContract(Action="http://tempuri.org/GetCaption")]
    string? GetCaption(int id);

    /// <summary>Полное количество и ID единственного проекта.</summary>
    [OperationContract(Action="http://tempuri.org/Search")]
    int Search(out int id,string searchText,string searchParams);
}

/// <summary>SOAP запрашивает сотрудника из аутентифицированного запроса.</summary>
public sealed class ProjectSoap(ProjectDirectory data,[FromKeyedServices("DS_user")] DbManager users,
    IHttpContextAccessor http) : IProjectSoap
{
    private T Read<T>(Func<int,CancellationToken,Task<T>> load)
    {
        var request=http.HttpContext;
        if(request?.User.Identity?.IsAuthenticated!=true) throw new FaultException("Доступ запрещён.");
        try
        {
            var ct=request.RequestAborted;
            var user=Employee.GetCurrentAsync(users,request.User.Identity.Name,ct).GetAwaiter().GetResult();
            if(user is not { Id:>0 }) throw new FaultException("Доступ запрещён.");
            return load(user.Id,ct).GetAwaiter().GetResult();
        }
        catch(Exception ex) when(ex is not FaultException and not OperationCanceledException)
        { throw new FaultException("Ошибка чтения бизнес-проектов."); }
    }

    /// <inheritdoc />
    public string? GetCaption(int id)=>Read(async (actor,ct)=>
    {
        if(id<=0) return null;
        try { return (await data.Read(actor,ProjectArea.Full,ProjectRead.Selected,ct,ids:[id])).Single().Name; }
        catch(FormatException) { return null; }
    });

    /// <inheritdoc />
    public int Search(out int id,string searchText,string searchParams)
    {
        var rows=Read((actor,ct)=>data.SearchSoap(actor,searchText??"",ct));
        id=rows.Length==1?rows[0]:0;
        return rows.Length;
    }
}
