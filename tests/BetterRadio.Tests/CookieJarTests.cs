using System;
using System.Collections.Generic;
using System.IO;
using BetterRadio.Api;
using Xunit;

namespace BetterRadio.Tests
{
    public class CookieJarTests
    {
        [Fact]
        public void StoresAndSendsBasicCookies()
        {
            var jar = new CookieJar();
            jar.SetFromResponse("https://example.com/login", new[]
            {
                "session=abc; Path=/; HttpOnly",
                "theme=dark; Path=/"
            });

            Assert.Equal(2, jar.Count);
            Assert.Equal("session=abc; theme=dark", jar.GetCookieHeader("https://example.com/app"));
            Assert.Equal("", jar.GetCookieHeader("https://other.com/app"));
            Assert.Equal("", jar.GetCookieHeader("https://sub.example.com/app"));
            Assert.Equal("", jar.GetCookieHeader("not a url"));

            List<HttpCookie> cookies = jar.GetCookies("https://example.com/");
            Assert.Equal(2, cookies.Count);
            Assert.True(cookies[0].HttpOnly);
            Assert.True(cookies[0].HostOnly);
        }

        [Fact]
        public void MatchesDomainAndPathBoundaries()
        {
            var jar = new CookieJar();
            jar.SetFromResponse("https://example.com/a/b/page", new[]
            {
                "wide=1; Domain=.example.com; Path=/",
                "scoped=2; Path=/a/b"
            });

            Assert.Equal("scoped=2; wide=1", jar.GetCookieHeader("https://example.com/a/b/c"));
            Assert.Equal("wide=1", jar.GetCookieHeader("https://sub.example.com/a/b/c"));
            Assert.Equal("wide=1", jar.GetCookieHeader("https://example.com/ax"));
            Assert.Equal("wide=1", jar.GetCookieHeader("http://example.com/"));
        }

        [Fact]
        public void UsesDefaultPathAndSecureRules()
        {
            var jar = new CookieJar();
            jar.SetFromResponse("https://example.com/app/page", new[] { "d=1" });
            jar.SetFromResponse("https://example.com/", new[] { "s=1; Secure; Path=/" });
            jar.SetFromResponse("http://example.com/", new[] { "ignored=1; Secure; Path=/" });

            HttpCookie d = jar.GetAll()[0];
            Assert.Equal("/app", d.Path);
            Assert.Equal("s=1", jar.GetCookieHeader("https://example.com/other"));
            Assert.Equal("d=1; s=1", jar.GetCookieHeader("https://example.com/app/x"));
            Assert.Equal("s=1", jar.GetCookieHeader("https://example.com/"));
            Assert.Equal("", jar.GetCookieHeader("http://example.com/"));
            Assert.Equal("s=1", jar.GetCookieHeader("wss://example.com/socket"));
            Assert.Equal("", jar.GetCookieHeader("ws://example.com/socket"));
            Assert.Equal(2, jar.Count);
        }

        [Fact]
        public void HandlesMaxAgeExpiryAndDeltaSeconds()
        {
            var jar = new CookieJar();
            jar.Set("https://example.com/", "session=abc; Path=/");
            Assert.Equal(1, jar.Count);

            jar.Set("https://example.com/", "session=; Max-Age=0; Path=/");
            Assert.Equal(0, jar.Count);
            Assert.Equal("", jar.GetCookieHeader("https://example.com/"));

            jar.Set("https://example.com/", "fresh=1; Max-Age=3600; Path=/");
            Assert.Equal(1, jar.Count);
            Assert.True(jar.GetAll()[0].ExpiresUtc.HasValue);

            jar.Set("https://example.com/", "old=1; Expires=Wed, 09 Jun 2021 10:18:14 GMT; Path=/");
            Assert.Equal(1, jar.Count);

            jar.Set("https://example.com/", "future=1; Expires=Wed, 09 Jun 2099 10:18:14 GMT; Path=/");
            Assert.Equal(2, jar.Count);
            Assert.Contains("future=1", jar.GetCookieHeader("https://example.com/"));
        }

        [Fact]
        public void ReplacesQuotedValuesAndIgnoresForeignDomain()
        {
            var jar = new CookieJar();
            jar.Set("https://example.com/", "tok=\"old\"; Path=/");
            Assert.Equal("tok=old", jar.GetCookieHeader("https://example.com/"));

            jar.Set("https://example.com/", "tok=new; Path=/");
            Assert.Equal(1, jar.Count);
            Assert.Equal("tok=new", jar.GetCookieHeader("https://example.com/"));

            jar.Set("https://example.com/", "evil=1; Domain=evil.com; Path=/");
            Assert.Equal(1, jar.Count);
            Assert.True(jar.Remove("tok", "example.com", "/"));
            Assert.Equal(0, jar.Count);
            Assert.False(jar.Remove("tok", "example.com", "/"));
        }

        [Fact]
        public void SavesAndLoadsCookies()
        {
            string path = Path.Combine(Path.GetTempPath(), "betterradio_cookies_" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                var source = new CookieJar();
                source.SetFromResponse("https://example.com/login", new[]
                {
                    "session=abc; Path=/; HttpOnly; Max-Age=3600",
                    "pref=dark; Domain=example.com; Path=/ui; Secure"
                });
                source.SetCookie("manual", "value", "example.com", "/", null, false, false);
                source.Save(path);

                var loaded = new CookieJar();
                Assert.True(loaded.Load(path));
                Assert.Equal(3, loaded.Count);
                Assert.Equal("pref=dark; session=abc; manual=value",
                    loaded.GetCookieHeader("https://example.com/ui/page"));
                Assert.Equal("session=abc; manual=value",
                    loaded.GetCookieHeader("https://example.com/other"));
                Assert.Equal("session=abc; manual=value",
                    loaded.GetCookieHeader("http://example.com/"));

                HttpCookie pref = loaded.GetAll().Find(delegate(HttpCookie c) { return c.Name == "pref"; });
                Assert.NotNull(pref);
                Assert.True(pref.Secure);
                Assert.False(pref.HostOnly);
                Assert.Equal("/ui", pref.Path);

                HttpCookie session = loaded.GetAll().Find(delegate(HttpCookie c) { return c.Name == "session"; });
                Assert.NotNull(session);
                Assert.True(session.HttpOnly);
                Assert.True(session.ExpiresUtc.HasValue);
            }
            finally
            {
                try { if (File.Exists(path)) File.Delete(path); } catch { }
            }
        }

        [Fact]
        public void LoadHandlesMissingAndMalformedFiles()
        {
            var jar = new CookieJar();
            Assert.False(jar.Load(Path.Combine(Path.GetTempPath(), "does_not_exist_" + Guid.NewGuid().ToString("N"))));
            string path = Path.Combine(Path.GetTempPath(), "betterradio_bad_" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                File.WriteAllText(path, "not json");
                Assert.False(jar.Load(path));
                File.WriteAllText(path, "[{\"name\":\"a\"}]");
                Assert.True(jar.Load(path));
                Assert.Equal(0, jar.Count);
            }
            finally
            {
                try { if (File.Exists(path)) File.Delete(path); } catch { }
            }
        }
    }
}
