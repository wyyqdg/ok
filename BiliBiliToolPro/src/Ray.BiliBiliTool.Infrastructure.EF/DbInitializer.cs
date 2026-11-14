using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Ray.BiliBiliTool.Domain;
using Ray.BiliBiliTool.Infrastructure.Helpers;

namespace Ray.BiliBiliTool.Infrastructure.EF;

public class DbInitializer(BiliDbContext context, IConfiguration configuration)
{
    private const string DefaultUserName = "admin";

    public async Task InitializeAsync()
    {
        await context.Database.MigrateAsync();

        await InitUserAsync();
    }

    private async Task InitUserAsync()
    {
        if (await context.Users.AnyAsync())
        {
            return;
        }

        var password = configuration["USER_WEB_INITIAL_ADMIN_PASSWORD"];
        if (string.IsNullOrWhiteSpace(password))
        {
            throw new InvalidOperationException(
                "Set USER_WEB_INITIAL_ADMIN_PASSWORD before creating the first administrator."
            );
        }

        var (hash, salt) = PasswordHelper.HashPassword(password);
        var adminUser = new User
        {
            Username = DefaultUserName,
            PasswordHash = hash,
            Salt = salt,
            Roles = ["Administrator"],
        };

        context.Users.Add(adminUser);
        await context.SaveChangesAsync();
    }
}
