using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace PcrMmch.Web.Data;

/// <summary>Jen pro nástroj dotnet-ef (generování migrací); k databázi se nepřipojuje.</summary>
public class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=design-time-only;Database=pcrmmch")
            .Options);
}
