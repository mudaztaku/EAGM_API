using EAGM.Api.Security;
using Microsoft.AspNetCore.Mvc;

namespace EAGM.Api.Controllers;

public sealed record ApiMessage(string Message);

[ApiController]
[Produces("application/json")]
public abstract class ApiControllerBase : ControllerBase
{
    protected CancellationToken Ct => HttpContext.RequestAborted;

    /// <summary>Login name of the user who owns the request's token.</summary>
    protected string CurrentUsername => User.Username();

    /// <summary>Upper-cased role of the user who owns the request's token.</summary>
    protected string CurrentRole => User.Role();

    protected ObjectResult Fail(string message, int status = StatusCodes.Status400BadRequest) =>
        StatusCode(status, new ApiMessage(message));

    protected OkObjectResult Done(string message) => Ok(new ApiMessage(message));

    protected ObjectResult NoActiveMeeting() => Fail("No active meeting.", StatusCodes.Status404NotFound);
}
