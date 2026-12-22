using Microsoft.EntityFrameworkCore;
using Velora.Database;

var cs = Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection") ?? throw new InvalidOperationException("Connection String not set");

var options = new DbContextOptionsBuilder<VeloraDbContext>()
    .UseSqlServer(cs)
    .Options;

await using var db = new VeloraDbContext(options);
await db.Database.MigrateAsync();

Console.WriteLine("Migrations applied");