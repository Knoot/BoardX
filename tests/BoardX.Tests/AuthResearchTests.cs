using System.Net;
using BoardX.AuthResearch;
using NUnit.Framework;

namespace BoardX.Tests;

public sealed class AuthResearchTests
{
    [TestCase("/", true)]
    [TestCase("https://example.invalid/", false)]
    [TestCase("/different", false)]
    public async Task EvaluatesSigninRedirectWithoutFollowingIt(string destination, bool expected)
    {
        using var handler = new Handler(message =>
        {
            Assert.That(message.Method, Is.EqualTo(HttpMethod.Post));
            Assert.That(message.RequestUri!.AbsoluteUri, Is.EqualTo("https://api.beatleader.com/signin"));
            Assert.That(message.Headers.UserAgent.ToString(), Is.EqualTo(ResearchHttp.UserAgent));
            return new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri(destination, UriKind.RelativeOrAbsolute) } };
        });
        using var session = new ResearchHttp(true, handler);
        Assert.That((await session.SignInAsync("synthetic", default)).Acceptable, Is.EqualTo(expected));
        Assert.ThrowsAsync<InvalidOperationException>(() => session.SignInAsync("synthetic", default));
        Assert.That(handler.Calls, Is.EqualTo(1));
    }

    [Test]
    public void RestrictsReadsAndDoesNotStartCancelledExchange()
    {
        using var handler = new Handler(_ => throw new InvalidOperationException());
        using var anonymous = new ResearchHttp(false, handler);
        using var session = new ResearchHttp(true, handler);
        Assert.ThrowsAsync<InvalidOperationException>(() => anonymous.ReadAsync("/user/id", default));
        Assert.ThrowsAsync<InvalidOperationException>(() => session.ReadAsync("https://example.invalid/user/id", default));
        Assert.ThrowsAsync<InvalidOperationException>(() => session.ReadAsync("/signout", default));
        Assert.ThrowsAsync<OperationCanceledException>(() => session.SignInAsync("synthetic", new CancellationToken(true)));
        Assert.That(handler.Calls, Is.Zero);
    }

    [TestCase("42", true)]
    [TestCase("\"42\"", true)]
    [TestCase("43", false)]
    [TestCase("{\"id\":\"42\"}", false)]
    public void ComparesOnlyReturnedSessionIdentity(string response, bool matches) =>
        Assert.That(ResearchHttp.MatchesIdentity(response, "42"), Is.EqualTo(matches));

    [Test]
    public void IsolatesRatingFieldsAndRejectsWrongChart()
    {
        const string hash = "7091e07305aab0e1e85f4c292c97750d138a9e4b";
        var body = $$$"""
            {"song":{"hash":"{{{hash}}}"},"difficulty":{"modeName":"Standard","difficultyName":"Expert",
            "stars":0,"techRating":null,"passRating":"invalid","modifierValues":{"fs":0.2}},"id":"omit"}
            """;
        var ratings = ResearchHttp.Ratings(ResearchHttp.Controls[0], body)!;
        Assert.That((double)ratings["stars"]!, Is.Zero);
        Assert.That(ratings["techRating"]!.Type, Is.EqualTo(Newtonsoft.Json.Linq.JTokenType.Null));
        Assert.That((string?)ratings["accRating"], Is.EqualTo("missing"));
        Assert.That((string?)ratings["passRating"], Is.EqualTo("invalid"));
        Assert.That((double)ratings["modifierValues"]!["fs"]!, Is.EqualTo(.2));
        Assert.That(ratings["id"], Is.Null);
        Assert.That(ResearchHttp.Ratings(ResearchHttp.Controls[1], body), Is.Null);
    }

    [Test]
    public void AcceptsNullModifierObjectsInUnrankedMetadata()
    {
        const string body = """
            {"song":{"hash":"a8587d0c94955b4d3e8bf4a699b16eb94a2b4b8a"},"difficulty":{
            "modeName":"Standard","difficultyName":"Expert","status":0,"stars":null,"modifiersRating":null,"modifierValues":null}}
            """;
        var ratings = ResearchHttp.Ratings(ResearchHttp.Controls[1], body)!;
        Assert.That(ratings["stars"]!.Type, Is.EqualTo(Newtonsoft.Json.Linq.JTokenType.Null));
        Assert.That((string?)ratings["modifierRatings"]!["fsStars"], Is.EqualTo("missing"));
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        internal int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            return Task.FromResult(send(request));
        }
    }
}
