using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace VisionForge.Camera;

public interface ICameraFactory
{
    ICamera Create(Models.CameraDefinition definition);
}
