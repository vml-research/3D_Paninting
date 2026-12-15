using System.Threading;
using Xunit;

namespace PaintWorld.Launcher.Tests
{
    public class LibraryStateTests
    {
        [Theory]
        [InlineData(false, false, "설치 후 시작")]
        [InlineData(true, false, "시작하기")]
        [InlineData(true, true, "업데이트 후 시작")]
        public void DescribesAction(bool installed, bool update, string action)
        {
            var view = LibraryState.For(new AppRuntime(), null, installed, update, true, "paint");
            Assert.True(view.Enabled);
            Assert.Equal(action, view.Action);
        }

        [Theory]
        [InlineData("game", true, false)]
        [InlineData("paint", false, false)]
        [InlineData("paint", true, true)]
        public void OfflineAvailability(string id, bool installed, bool allowed)
        {
            var rt = new AppRuntime();
            Assert.Equal(allowed, LibraryState.For(rt, null, installed, false, false, id).Enabled);
            Assert.False(LibraryState.For(rt, "등록 대기", installed, false, false, id).Enabled);
        }

        [Theory]
        [InlineData("waiting", true)]
        [InlineData("download", true)]
        [InlineData("install", false)]
        [InlineData("verify", false)]
        [InlineData("running", false)]
        public void OnlyStudentTransfersCanBeCancelled(string stage, bool cancel)
        {
            using (var token = new CancellationTokenSource())
            {
                var rt = new AppRuntime { Stage = stage, Cancel = token, Total = 200, Received = 130, QueuePosition = 3 };
                Assert.False(LibraryState.For(rt, null, false, false, true, "paint").Enabled);
                rt.StudentStarted = true;
                var view = LibraryState.For(rt, null, false, false, true, "paint", true);
                Assert.Equal(cancel, view.Cancel);
                Assert.Equal(cancel, view.Enabled);
                if (stage == "waiting") Assert.Contains("3대", view.Hint);
                if (stage == "download") Assert.Equal(65, view.Percent);
            }
        }

        [Fact]
        public void EmbeddedArtworkIsAvailableWithoutNetwork()
        {
            foreach (var id in new[] { "paint", "game" })
                using (var image = typeof(LibraryState).Assembly.GetManifestResourceStream($"cover.{id}.jpg"))
                    Assert.NotNull(image);
        }
    }
}
