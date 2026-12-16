using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AntennaReader.Infrastructure;
using Docnet.Core;
using Docnet.Core.Models;
using Docnet.Core.Readers;

namespace AntennaReader.Services
{
    /// <summary>
    /// Turns the pages of a PDF file into pictures: small ones for the tray, and a full one of the page the user opens, written as
    /// a PNG file so that it opens like any other picture.
    /// </summary>
    public static class PdfPageService
    {
        private const double ThumbnailScale = 0.2; // of the page's size in points (1/72 inch): an A4 page is 119 x 168 px
        private const double PictureScale = 3.0;   // 216 dots per inch: an A4 page is 1786 x 2525 px

        #region Helper Function (Read Thumbnails)
        /// <summary>
        /// a small picture of every page, in page order
        /// </summary>
        public static List<BitmapSource> ReadThumbnails(string pdfPath)
        {
            List<BitmapSource> thumbnails = new List<BitmapSource>();
            using IDocReader document = DocLib.Instance.GetDocReader(pdfPath, new PageDimensions(ThumbnailScale));
            for (int pageIndex = 0; pageIndex < document.GetPageCount(); pageIndex++)
            {
                thumbnails.Add(PagePicture(document, pageIndex));
            }
            return thumbnails;
        }
        #endregion

        #region Helper Function (Write Page Picture)
        /// <summary>
        /// writes one page (counted from 1) as a PNG file into the page folder and returns its path
        /// </summary>
        public static string WritePagePicture(string pdfPath, int pageNumber)
        {
            using IDocReader document = DocLib.Instance.GetDocReader(pdfPath, new PageDimensions(PictureScale));
            BitmapSource picture = PagePicture(document, pageNumber - 1);

            Directory.CreateDirectory(AppPaths.PageFolder);
            string picturePath = Path.Combine(AppPaths.PageFolder, $"{Path.GetFileNameWithoutExtension(pdfPath)}_p{pageNumber}.png");
            PngBitmapEncoder encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(picture));
            using FileStream stream = File.Create(picturePath);
            encoder.Save(stream);
            return picturePath;
        }
        #endregion

        #region Helper Function (Clear Page Pictures)
        /// <summary>
        /// deletes the page pictures of earlier sessions: each is only read once, when its page is opened
        /// </summary>
        public static void ClearPagePictures()
        {
            try
            {
                if (Directory.Exists(AppPaths.PageFolder))
                {
                    Directory.Delete(AppPaths.PageFolder, recursive: true);
                }
            }
            catch (Exception)
            {
                // a file still in use stays; it is overwritten when its page is opened again
            }
        }
        #endregion

        #region Helper Function (Page Picture)
        /// <summary>
        /// one page (counted from 0) on white paper, ready to be used on any thread
        /// </summary>
        private static BitmapSource PagePicture(IDocReader document, int pageIndex)
        {
            using IPageReader page = document.GetPageReader(pageIndex);
            int width = page.GetPageWidth();
            int height = page.GetPageHeight();
            byte[] pixels = page.GetImage(); // blue, green, red, alpha

            // 1. a page has no paper of its own: where nothing is drawn it is see-through
            for (int i = 0; i < pixels.Length; i += 4)
            {
                int alpha = pixels[i + 3];
                for (int channel = 0; channel < 3; channel++)
                {
                    pixels[i + channel] = (byte)((pixels[i + channel] * alpha + 255 * (255 - alpha)) / 255);
                }
            }

            // 2. the alpha byte is left out
            BitmapSource picture = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, width * 4);
            picture.Freeze();
            return picture;
        }
        #endregion
    }
}
