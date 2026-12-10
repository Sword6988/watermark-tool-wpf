using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WatermarkTool.Core.Imaging;
using Color = System.Drawing.Color;

namespace WatermarkTool.App.Infrastructure
{
    /// <summary>
    /// <see cref="RgbaImage"/> → WPF <see cref="BitmapSource"/>。
    ///
    /// 预览先铺一层白底（页面本身就是白的），得到完全不透明的结果，
    /// 这样只需交换 R/B 通道即可，**不必做预乘**，也避免 WPF 合成器在半透明
    /// 边缘上出现色边。
    ///
    /// 「丝滑」关键：调参时每帧的显示尺寸不变，复用同一个 <see cref="WriteableBitmap"/>
    /// 只写像素，而不是每帧 <c>BitmapSource.Create</c> 一块新位图再让 Image.Source
    /// 换对象。原地 <c>WritePixels</c> 由 WPF 合成器直接刷新，视觉上是「上一帧 →
    /// 下一帧」一次替换，既无空白帧也少一次大数组分配 / GC。
    /// </summary>
    public static class BitmapBridge
    {
        public static BitmapSource ToBitmapSource(RgbaImage image, Color background)
        {
            WriteableBitmap unused = null;
            return ToBitmapSource(image, background, ref unused);
        }

        /// <param name="reusable">
        /// UI 线程持有的复用位图。尺寸一致时原地写入并返回同一对象（调用方
        /// <c>Set(ref ...)</c> 因此不会触发 PropertyChanged，正好避免 Image 重新
        /// 绑定 Source）；尺寸变化时新建并回写。清空文件 / 报错时由调用方置 null。
        /// </param>
        public static BitmapSource ToBitmapSource(RgbaImage image, Color background,
                                                  ref WriteableBitmap reusable)
        {
            var flat = image.Flatten(background);
            var w = flat.Width;
            var h = flat.Height;
            var src = flat.Pixels;
            var bytes = new byte[src.Length];
            for (var i = 0; i < src.Length; i += 4)
            {
                bytes[i] = src[i + 2];      // B
                bytes[i + 1] = src[i + 1];  // G
                bytes[i + 2] = src[i];      // R
                bytes[i + 3] = 255;         // A（已铺底，恒不透明）
            }

            var rect = new Int32Rect(0, 0, w, h);
            var stride = w * 4;
            if (reusable != null && reusable.PixelWidth == w && reusable.PixelHeight == h)
            {
                // WritePixels 内部会锁 back buffer 并触发 Changed，Image 随即重绘；
                // 此处不要再套 Lock/Unlock，也不 Freeze（冻结后就不能再写）。
                reusable.WritePixels(rect, bytes, stride, 0, 0);
                return reusable;
            }

            var bmp = new WriteableBitmap(w, h, 96, 96, PixelFormats.Pbgra32, null);
            bmp.WritePixels(rect, bytes, stride, 0, 0);
            reusable = bmp;
            return bmp;
        }
    }
}
