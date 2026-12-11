using Lapis.Launcher.Drivers.Depot;
using Lapis.Launcher.Drivers.Steam;
using Shouldly;

namespace Lapis.Launcher.Drivers.Tests;

public class DepotAndSteamTests
{
    private sealed class CountingFactory(Func<HttpRequestMessage, string> body) : IHttpClientFactory
    {
        public int Requests;
        public HttpClient CreateClient(string name) => new(new Handler(this, body));
        private sealed class Handler(CountingFactory owner, Func<HttpRequestMessage, string> body) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Interlocked.Increment(ref owner.Requests);
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(body(request)) });
            }
        }
    }

    [Fact]
    public void Tool_arguments_split_like_a_command_line_and_fill_placeholders_without_a_shell()
    {
        var context = new ExternalToolContext(480, "Space; war && calc", "D:/Games");

        var args = ExternalToolArguments.Expand("--app {appId} --name \"{title}\" --out {installRoot}", context);

        args.Count.ShouldBe(6);
        args[1].ShouldBe("480");
        args[3].ShouldBe("Space; war && calc");
        ExternalToolArguments.Split("a \"b c\" d").ShouldBe(["a", "b c", "d"]);
        ExternalToolArguments.SplitProblem("a \"unterminated").ShouldNotBeNull();
    }

    [Theory]
    [InlineData("Downloading 42% done", 42.0)]
    [InlineData("progress 7.5% 99%", 99.0)]
    [InlineData("no numbers", null)]
    [InlineData(null, null)]
    public void The_last_percentage_in_a_line_is_the_progress(string? line, double? expected)
        => ExternalToolProcess.ReadProgress(line).ShouldBe(expected);

    [Fact]
    public void Folder_names_made_from_titles_are_safe()
    {
        var name = ExternalToolArguments.SafeFolderName("Half/Life: <2>?", 220);

        name.ShouldNotContain("/");
        name.ShouldNotContain(":");
        name.ShouldNotContain("?");
        name.ShouldNotBeEmpty();
    }

    [Fact]
    public void Steam_parsers_read_objects_and_ignore_empty_arrays()
    {
        SteamStore.ParseRanks("""{"response":{"ranks":[{"rank":1,"appid":730},{"rank":2,"appid":570}]}}""").ShouldBe([730, 570]);
        SteamStore.ParseRanks("""{"response":[]}""").ShouldBeEmpty();
        SteamStore.ParseSearchIds("""{"items":[{"id":10},{"id":20}]}""").ShouldBe([10, 20]);
        SteamStore.ParseSearchIds("[]").ShouldBeEmpty();
        SteamStore.ParseRanks("not json").ShouldBeEmpty();
    }

    [Fact]
    public void Store_page_text_is_plain()
    {
        SteamStore.Text("<p>Hello <b>world</b></p><br>Bye").ShouldNotContain("<");
        SteamStore.Text(null).ShouldBeNullOrEmpty();
    }

    [Fact]
    public async Task Details_are_cached_so_browsing_does_not_exhaust_steams_rate_limit()
    {
        var factory = new CountingFactory(_ => """{"480":{"success":true,"data":{"name":"Spacewar","type":"game","steam_appid":480}}}""");
        var store = new SteamStore(factory);

        var first = await store.DetailsAsync(480);
        var second = await store.DetailsAsync(480);

        first!.Name.ShouldBe("Spacewar");
        second!.Name.ShouldBe("Spacewar");
        factory.Requests.ShouldBe(1);
    }

    [Fact]
    public async Task A_failing_steam_is_an_empty_result_not_an_exception()
    {
        var store = new SteamStore(new ThrowingFactory());

        (await store.DetailsAsync(480)).ShouldBeNull();
        (await store.SearchAsync("space")).ShouldBeEmpty();
        (await new SteamDiscoverProvider(store).SearchAsync("space")).ShouldBeEmpty();
    }

    private sealed class ThrowingFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new Boom());
        private sealed class Boom : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => throw new HttpRequestException("offline");
        }
    }
}
