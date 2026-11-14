using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Ray.BiliBiliTool.Infrastructure.EF;
using Ray.BiliBiliTool.Infrastructure.Helpers;

namespace Ray.BiliBiliTool.Web.UnitTests;

public class DbInitializerTests
{
    [Fact]
    public async Task InitializeAsync_CreatesConfiguredAdminAndPreservesExistingCredentials()
    {
        const string password = "unit-test-bootstrap-password";
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Sqlite"] = "Data Source=:memory:",
                    ["USER_WEB_INITIAL_ADMIN_PASSWORD"] = password,
                }
            )
            .Build();
        await using var context = new BiliDbContext(configuration);
        await context.Database.OpenConnectionAsync();
        // Web logging creates this table before the initial EF replacement migration.
        await context.Database.ExecuteSqlRawAsync(
            "CREATE TABLE bili_logs (id INTEGER PRIMARY KEY)"
        );
        var initializer = new DbInitializer(context, configuration);

        await initializer.InitializeAsync();

        var admin = Assert.Single(await context.Users.AsNoTracking().ToListAsync());
        Assert.Equal("admin", admin.Username);
        Assert.Contains("Administrator", admin.Roles);
        Assert.True(PasswordHelper.VerifyPassword(password, admin.Salt, admin.PasswordHash));

        configuration["USER_WEB_INITIAL_ADMIN_PASSWORD"] = null;
        await initializer.InitializeAsync();

        var preserved = Assert.Single(await context.Users.AsNoTracking().ToListAsync());
        Assert.Equal(admin.PasswordHash, preserved.PasswordHash);
        Assert.Equal(admin.Salt, preserved.Salt);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public async Task InitializeAsync_RequiresPasswordForFirstAdmin(string? password)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Sqlite"] = "Data Source=:memory:",
                    ["USER_WEB_INITIAL_ADMIN_PASSWORD"] = password,
                }
            )
            .Build();
        await using var context = new BiliDbContext(configuration);
        await context.Database.OpenConnectionAsync();
        // Web logging creates this table before the initial EF replacement migration.
        await context.Database.ExecuteSqlRawAsync(
            "CREATE TABLE bili_logs (id INTEGER PRIMARY KEY)"
        );
        var initializer = new DbInitializer(context, configuration);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            initializer.InitializeAsync()
        );

        Assert.Contains("USER_WEB_INITIAL_ADMIN_PASSWORD", error.Message);
        Assert.Empty(await context.Users.ToListAsync());
    }
}
