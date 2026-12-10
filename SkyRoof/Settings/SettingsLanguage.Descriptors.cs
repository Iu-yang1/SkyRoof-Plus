using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;

namespace SkyRoof
{
  internal static partial class SettingsLanguage
  {
    private sealed class LocalizedProvider : TypeDescriptionProvider
    {
      private readonly TypeDescriptionProvider parent;
      internal LocalizedProvider(TypeDescriptionProvider parent) => this.parent = parent;

      public override ICustomTypeDescriptor GetTypeDescriptor(Type objectType, object? instance) =>
        new LocalizedDescriptor(parent.GetTypeDescriptor(objectType, instance));
    }

    private sealed class LocalizedDescriptor : CustomTypeDescriptor
    {
      internal LocalizedDescriptor(ICustomTypeDescriptor? parent) : base(parent) { }

      public override PropertyDescriptorCollection GetProperties() =>
        Wrap(base.GetProperties());

      public override PropertyDescriptorCollection GetProperties(Attribute[]? attributes) =>
        Wrap(base.GetProperties(attributes));

      private static PropertyDescriptorCollection Wrap(PropertyDescriptorCollection items) =>
        new(items.Cast<PropertyDescriptor>().Select(p =>
          (PropertyDescriptor)new LocalizedProperty(p)).ToArray(), true);
    }

    private sealed class LocalizedProperty : PropertyDescriptor
    {
      private readonly PropertyDescriptor source;
      internal LocalizedProperty(PropertyDescriptor source)
        : base(source, source.Attributes.Cast<Attribute>().ToArray()) =>
        this.source = source;

      public override string DisplayName => DisplayFor(source);
      public override string Category => SettingsChineseSupplement.CategoryFor(source.Category, Current);
      public override string Description => DescriptionFor(source);
      public override bool IsReadOnly => source.IsReadOnly;
      public override Type ComponentType => source.ComponentType;
      public override Type PropertyType => source.PropertyType;
      public override TypeConverter Converter => SettingsChineseSupplement.ConverterFor(source.PropertyType, source.Converter);
      public override object? GetEditor(Type editorBaseType) => source.GetEditor(editorBaseType);
      public override bool CanResetValue(object component) => source.CanResetValue(component);
      public override object? GetValue(object? component) => source.GetValue(component);
      public override void ResetValue(object component) => source.ResetValue(component);
      public override void SetValue(object? component, object? value) => source.SetValue(component, value);
      public override bool ShouldSerializeValue(object component) => source.ShouldSerializeValue(component);
      public override void AddValueChanged(object component, EventHandler handler) =>
        source.AddValueChanged(component, handler);
      public override void RemoveValueChanged(object component, EventHandler handler) =>
        source.RemoveValueChanged(component, handler);
    }
  }
}
