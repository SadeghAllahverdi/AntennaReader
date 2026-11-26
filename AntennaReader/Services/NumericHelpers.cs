using OpenCvSharp;

namespace AntennaReader.Services
{
    /// <summary>
    /// Steps that more than one service needs, written once.
    /// </summary>
    internal static class NumericHelpers
    {
        #region Helper Function (As BGR)
        /// <summary>
        /// 8-bit grey, BGR or BGRA image -> new 8-bit BGR copy, alpha dropped (port of calibrate._as_bgr; WPF decodes most PNGs
        /// as Bgr32 -> BGRA). the caller disposes it
        /// </summary>
        public static Mat AsBgr(Mat image)
        {
            Mat imageBgr = new Mat();
            if (image.Channels() == 4)
            {
                Cv2.CvtColor(image, imageBgr, ColorConversionCodes.BGRA2BGR);
            }
            else if (image.Channels() == 1)
            {
                Cv2.CvtColor(image, imageBgr, ColorConversionCodes.GRAY2BGR);
            }
            else
            {
                image.CopyTo(imageBgr);
            }
            return imageBgr;
        }
        #endregion
    }
}
