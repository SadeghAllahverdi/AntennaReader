using System;
using OpenCvSharp;
using OpenCvSharp.WpfExtensions;

namespace AntennaReader.Services
{
    /// <summary>
    /// Hands the canvas's picture to the detection services.
    /// </summary>
    public static class CanvasImageService
    {
        #region Helper Function (Read Background Image)
        /// <summary>
        /// background image of the canvas as an 8-bit colour Mat (BGRA for a Bgr32 bitmap), rotated the way the canvas draws it. the caller disposes it.
        /// </summary>
        public static Mat ReadBackgroundImage(DrawingCanvas canvas)
        {
            using Mat sourceImage = BitmapSourceConverter.ToMat(canvas.BackgroundImage!);
            Mat workingImage = new Mat();
            if (Math.Abs(canvas.BackgroundRotation) > 0.1)
            {
                Point2f centre = new Point2f(sourceImage.Width / 2f, sourceImage.Height / 2f);
                using Mat rotation = Cv2.GetRotationMatrix2D(centre, -canvas.BackgroundRotation, 1.0);
                Cv2.WarpAffine(sourceImage, workingImage, rotation, sourceImage.Size());
            }
            else
            {
                sourceImage.CopyTo(workingImage);
            }
            return workingImage;
        }
        #endregion
    }
}
