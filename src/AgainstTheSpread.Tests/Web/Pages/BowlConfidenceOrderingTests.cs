using System.Net;
using System.Net.Http.Json;
using AgainstTheSpread.Core.Models;
using AgainstTheSpread.Web.Services;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace AgainstTheSpread.Tests.Web.Pages;

public class BowlConfidenceOrderingTests : TestContext
{
    public BowlConfidenceOrderingTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        var client = new HttpClient(new LinesHandler()) { BaseAddress = new Uri("https://example.test/") };
        var logos = Substitute.For<ITeamLogoService>();
        logos.InitializeAsync(Arg.Any<HttpClient>()).Returns(Task.CompletedTask);
        var colors = Substitute.For<ITeamColorService>();
        colors.InitializeAsync(Arg.Any<HttpClient>()).Returns(Task.CompletedTask);
        Services.AddLogging();
        Services.AddSingleton(client);
        Services.AddSingleton(logos);
        Services.AddSingleton(colors);
        Services.AddSingleton<ApiService>();
    }

    [Fact]
    public void GamesStartWithUniqueConfidenceInAscendingOrder()
    {
        var cut = RenderComponent<AgainstTheSpread.Web.Pages.BowlPicks>();
        cut.Find("#userName").Change("Test User");
        cut.Find("button.btn-primary.btn-lg").Click();
        var cards = cut.FindAll(".bowl-game-card");
        Assert.Equal(40, cards.Count);
        for (int i = 0; i < 40; i++)
        {
            Assert.Contains($"Game {i + 1}:", cards[i].TextContent);
            Assert.Equal((i + 1).ToString(), cards[i].QuerySelector("select option:checked")!.GetAttribute("value"));
        }
    }

    [Theory]
    [InlineData(3, 5, new[] { 1, 2, 4, 5, 3, 6 })]
    [InlineData(5, 3, new[] { 1, 2, 5, 3, 4, 6 })]
    public void ChangingConfidenceInsertsAndShiftsInterveningGames(int from, int to, int[] expected)
    {
        var cut = RenderComponent<AgainstTheSpread.Web.Pages.BowlPicks>();
        cut.Find("#userName").Change("Test User");
        cut.Find("button.btn-primary.btn-lg").Click();
        cut.Find($"#confidence-{from}").Change(to.ToString());
        var cards = cut.FindAll(".bowl-game-card");
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.Contains($"Game {expected[i]}:", cards[i].TextContent);
            Assert.Equal((i + 1).ToString(), cards[i].QuerySelector("select option:checked")!.GetAttribute("value"));
        }
    }

    [Fact]
    public void ChangingConfidencePreservesSelections()
    {
        var cut = RenderComponent<AgainstTheSpread.Web.Pages.BowlPicks>();
        cut.Find("#userName").Change("Test User");
        cut.Find("button.btn-primary.btn-lg").Click();
        var gameOne = cut.FindAll(".bowl-game-card").Single(c => c.TextContent.Contains("Game 1:"));
        gameOne.QuerySelectorAll(".btn-group-vertical button")[0].Click();
        gameOne = cut.FindAll(".bowl-game-card").Single(c => c.TextContent.Contains("Game 1:"));
        gameOne.QuerySelectorAll(".btn-group-vertical button")[2].Click();
        cut.Find("#confidence-1").Change("40");
        var cards = cut.FindAll(".bowl-game-card");
        Assert.Contains("Game 2:", cards[0].TextContent);
        Assert.Contains("Game 1:", cards[39].TextContent);
        Assert.Equal("1", cards[0].QuerySelector("select option:checked")!.GetAttribute("value"));
        Assert.Equal("40", cards[39].QuerySelector("select option:checked")!.GetAttribute("value"));
        Assert.Equal("true", cards[39].QuerySelectorAll(".btn-group-vertical button")[0].GetAttribute("aria-pressed"));
        Assert.Equal("true", cards[39].QuerySelectorAll(".btn-group-vertical button")[2].GetAttribute("aria-pressed"));
    }

    private sealed class LinesHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var lines = new BowlLines { Year = DateTime.Now.Year, Games = Enumerable.Range(1, 40).Reverse().Select(i => new BowlGame {
                GameNumber = i, BowlName = $"Bowl {i}", Favorite = $"Favorite {i}", Underdog = $"Underdog {i}", GameDate = new DateTime(2026, 12, 20)
            }).ToList() };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(lines) });
        }
    }
}
