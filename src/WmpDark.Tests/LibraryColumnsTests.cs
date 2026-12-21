using Xunit;

namespace WmpDark.Tests
{
    public class LibraryColumnsTests
    {
        [Fact]
        public void TitleColumnStartsAtItsDefaultWidth()
        {
            var columns = new LibraryColumns();
            Assert.Equal(200, columns.WidthOf("Title").Value);
            Assert.Equal(200, columns.WidthValue("Title"));
        }

        [Fact]
        public void ExpandingAColumnUpdatesItsWidthAndTheTotalWidth()
        {
            var columns = new LibraryColumns();
            double before = columns.TotalWidth;

            columns.SetWidth("Title", 280);

            Assert.Equal(280, columns.WidthValue("Title"));
            Assert.Equal(before + 80, columns.TotalWidth, 3);
        }

        [Fact]
        public void ShrinkingAColumnStopsAtItsMinimumWidth()
        {
            var columns = new LibraryColumns();

            columns.SetWidth("Title", 10);

            Assert.Equal(80, columns.WidthValue("Title"));
        }

        [Fact]
        public void ExpandingAColumnStopsAtItsMaximumWidth()
        {
            var columns = new LibraryColumns();

            columns.SetWidth("Title", 5000);

            Assert.Equal(800, columns.WidthValue("Title"));
        }

        [Fact]
        public void AColumnCanBeResizedBothWays()
        {
            var columns = new LibraryColumns();

            columns.SetWidth("Length", 120);
            Assert.Equal(120, columns.WidthValue("Length"));

            columns.SetWidth("Length", 50);
            Assert.Equal(50, columns.WidthValue("Length"));
        }

        [Fact]
        public void ResizingNotifiesEveryBindingOnTheColumns()
        {
            var columns = new LibraryColumns();
            string? changed = null;
            columns.PropertyChanged += (_, e) => changed = e.PropertyName;

            columns.SetWidth("Title", 300);

            Assert.Equal(string.Empty, changed);
        }

        [Fact]
        public void ResetWidthRestoresTheDefault()
        {
            var columns = new LibraryColumns();
            columns.SetWidth("Album", 260);

            columns.ResetWidth("Album");

            Assert.Equal(120, columns.WidthValue("Album"));
        }

        [Fact]
        public void AHiddenColumnReportsZeroAndIgnoresResizing()
        {
            var columns = new LibraryColumns();
            columns.Hide(new[] { "Composer" });

            columns.SetWidth("Composer", 200);

            Assert.Equal(0, columns.WidthOf("Composer").Value);
            Assert.Equal(0, columns.WidthValue("Composer"));
        }

        [Fact]
        public void AChosenWidthSurvivesHidingAndShowingTheOtherColumns()
        {
            var columns = new LibraryColumns();
            columns.SetWidth("Length", 100);

            columns.Hide(new[] { "Composer" });
            columns.Hide(new string[0]);

            Assert.Equal(100, columns.WidthValue("Length"));
        }

        [Fact]
        public void UnknownColumnsAreIgnored()
        {
            var columns = new LibraryColumns();
            double before = columns.TotalWidth;

            columns.SetWidth("NoSuchColumn", 300);

            Assert.Equal(0, columns.WidthValue("NoSuchColumn"));
            Assert.Equal(before, columns.TotalWidth, 3);
        }
    }
}
