using FirebaseAdmin.Auth.Hash;
using System.Linq;
using System.Web.Mvc;

public class ApiClientAuthorizeAttribute : ActionFilterAttribute
{
    public override void OnActionExecuting(ActionExecutingContext filterContext)
    {
        if (!IsAuthorized(filterContext.HttpContext.Request))
        {
            filterContext.Result = new HttpStatusCodeResult(403);
            return;
        }
        base.OnActionExecuting(filterContext);
    }

    public static bool IsAuthorized(System.Web.HttpRequestBase request)
    {
        string clientId = request.Headers["X-Client-Id"];
        string clientSecret = request.Headers["X-Client-Secret"];

        if (string.IsNullOrEmpty(clientId) || string.IsNullOrEmpty(clientSecret))
        {
            return false;
        }

        var client = ApiClientCache.Get(clientId);

        if (client == null)
        {
            return false;
        }

        if (!BCrypt.Net.BCrypt.Verify(clientSecret, client.ClientSecretHash))
        {
            return false;
        }

        // IP whitelist
        if (!string.IsNullOrEmpty(client.AllowedIPs))
        {
            var ip = request.UserHostAddress;

            if (!client.AllowedIPs.Split(',').Contains(ip))
            {
                return false;
            }
        }

        return true;
    }
}
