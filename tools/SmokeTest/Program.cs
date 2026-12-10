using System;
using System.IO;
using WatermarkTool.Core.Diagnostics;

namespace SmokeTest
{
    /// <summary>
    /// 开发期冒烟入口：跑核心自检（不依赖界面）。
    /// 用法：<c>SmokeTest.exe [输出目录]</c>，退出码 0 = 全部通过。
    /// </summary>
    internal static class Program
    {
        private static int Main(string[] args)
        {
            var outDir = args.Length > 0
                ? args[0]
                : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "selftest-out");
            try
            {
                return SelfTest.Run(outDir);
            }
            catch (Exception ex)
            {
                Console.WriteLine("[FAIL] 自检异常终止：" + ex);
                return 2;
            }
        }
    }
}
