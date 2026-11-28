using Inkwell.Cron;
using Microsoft.Extensions.Configuration;

namespace Inkwell.Tests;

public class RuntimeConfigurationTests
{
    [Fact]
    public void Cron_schedule_overrides_accept_seconds_and_report_invalid_setting()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?> { ["Cron:prune"] = "*/2 * * * * *" }
            )
            .Build();
        Assert.Equal("*/2 * * * * *", CronSetup.Expression(config, "prune", "0 3 * * *"));
        Assert.Equal(Runwick.ScheduleCronFormat.SixField, CronSetup.Format("*/2 * * * * *"));

        config["Cron:prune"] = "invalid";
        Assert.Contains(
            "Cron:prune",
            Assert
                .Throws<InvalidOperationException>(
                    () => CronSetup.Expression(config, "prune", "0 3 * * *")
                )
                .Message
        );
    }
}
