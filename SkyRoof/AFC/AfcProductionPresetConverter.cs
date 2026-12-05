using System;
using System.ComponentModel;
using System.Globalization;
using SkyRoof.AFC;

namespace SkyRoof
{
  public sealed class AfcProductionPresetConverter : EnumConverter
  {
    public AfcProductionPresetConverter():base(typeof(AfcAcquisitionPreset)) { }
    public override StandardValuesCollection GetStandardValues(ITypeDescriptorContext? context)
      =>new(new[]{AfcAcquisitionPreset.Adaptive,AfcAcquisitionPreset.Fast,AfcAcquisitionPreset.Sensitive});
    public override object? ConvertFrom(ITypeDescriptorContext? context,CultureInfo? culture,object value)
      =>value is string name&&Enum.TryParse<AfcAcquisitionPreset>(name,true,out var preset)
        ?AfcProductionPresets.Normalize(preset):base.ConvertFrom(context,culture,value);
  }
}
