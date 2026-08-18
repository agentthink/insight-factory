using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace VisionForge.Camera;

public interface ICamera : IDisposable
{
    bool IsOpen { get; }
    bool Open();
    Mat Capture();
    void Close();
}
