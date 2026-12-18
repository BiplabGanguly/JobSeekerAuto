using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Data.SqlClient;

namespace JobSeekerAutoSource.Pages.Account;

public abstract class AccountFormModel : PageModel
{
    public override async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        var result = await next();
        // EF may wrap SQL connection failures. Leave unrelated errors to the normal handler.
        for (var error = result.Exception; error != null; error = error.InnerException)
        {
            if (error is not SqlException sql || (sql.Class < 20 && sql.Number is not (-2 or 208 or 4060 or 18456))) continue;

            var missingTable = sql.Number == 208;
            var advice = sql.Number switch
            {
                208 => "Check the selected database and EF migrations.",
                4060 or 18456 => "Check the database name, SQL login and permissions in ConnectionStrings__DefaultConnection.",
                _ => "Check SQL Server connectivity and DNS."
            };
            HttpContext.RequestServices.GetRequiredService<ILogger<AccountFormModel>>()
                .LogError("Account database unavailable (SQL error {Number}). {Advice}", sql.Number, advice);
            Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            ModelState.AddModelError("", missingTable
                ? "The account tables are missing. Ask the administrator to check the selected database and apply the required migrations."
                : "The account database is unavailable. Please try again later.");
            result.ExceptionHandled = true;
            result.Result = Page();
            break;
        }
    }
}
