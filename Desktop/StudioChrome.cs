using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;

namespace Neos.Desktop;

internal static class StudioChrome {
 static Brush BrushAt(string code){var b=(Brush)new BrushConverter().ConvertFromString(code)!;b.Freeze();return b;}
 static Binding Parent(string property)=>new(property){RelativeSource=RelativeSource.TemplatedParent};
 internal static readonly ControlTemplate RoundButton=MakeButton();
 internal static readonly ControlTemplate NavigationButton=MakeNavigationButton();
 static ControlTemplate MakeNavigationButton(){
  var ct=new ControlTemplate(typeof(Button));
  var border=new FrameworkElementFactory(typeof(Border),"NavigationChrome");
  border.SetValue(Border.CornerRadiusProperty,new CornerRadius(8));
  border.SetValue(UIElement.SnapsToDevicePixelsProperty,true);
  border.SetBinding(Border.BackgroundProperty,Parent("Background"));
  border.SetBinding(Border.BorderBrushProperty,Parent("BorderBrush"));
  border.SetValue(Border.BorderThicknessProperty,new Thickness(1));
  var presenter=new FrameworkElementFactory(typeof(ContentPresenter));
  presenter.SetBinding(FrameworkElement.HorizontalAlignmentProperty,Parent("HorizontalContentAlignment"));
  presenter.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
  presenter.SetBinding(FrameworkElement.MarginProperty,Parent("Padding"));
  presenter.SetBinding(ContentPresenter.ContentProperty,Parent("Content"));
  border.AppendChild(presenter);ct.VisualTree=border;
  foreach(var prop in new[]{UIElement.IsMouseOverProperty,UIElement.IsKeyboardFocusedProperty}){
   var focus=new Trigger{Property=prop,Value=true};
   focus.Setters.Add(new Setter(Border.BorderBrushProperty,BrushAt("#72ACD7"),"NavigationChrome"));
   ct.Triggers.Add(focus);
  }
  return ct;
 }

 static ControlTemplate MakeButton(){
  var ct=new ControlTemplate(typeof(Button));
  var border=new FrameworkElementFactory(typeof(Border),"Chrome");
  border.SetValue(Border.CornerRadiusProperty,new CornerRadius(8));
  border.SetValue(UIElement.SnapsToDevicePixelsProperty,true);
  border.SetBinding(Border.BackgroundProperty,Parent("Background"));
  border.SetBinding(Border.BorderBrushProperty,Parent("BorderBrush"));
  border.SetBinding(Border.BorderThicknessProperty,Parent("BorderThickness"));
  var presenter=new FrameworkElementFactory(typeof(ContentPresenter));
  presenter.SetValue(ContentPresenter.RecognizesAccessKeyProperty,true);
  presenter.SetBinding(FrameworkElement.HorizontalAlignmentProperty,Parent("HorizontalContentAlignment"));
  presenter.SetBinding(FrameworkElement.VerticalAlignmentProperty,Parent("VerticalContentAlignment"));
  presenter.SetBinding(FrameworkElement.MarginProperty,Parent("Padding"));
  presenter.SetBinding(ContentPresenter.ContentProperty,Parent("Content"));
  presenter.SetBinding(ContentPresenter.ContentTemplateProperty,Parent("ContentTemplate"));
  border.AppendChild(presenter);ct.VisualTree=border;
  void Opacity(DependencyProperty prop,double amount){var t=new Trigger{Property=prop,Value=true};t.Setters.Add(new Setter(UIElement.OpacityProperty,amount,"Chrome"));ct.Triggers.Add(t);}
  Opacity(UIElement.IsMouseOverProperty,.88);Opacity(ButtonBase.IsPressedProperty,.73);
  var focus=new Trigger{Property=UIElement.IsKeyboardFocusedProperty,Value=true};
  focus.Setters.Add(new Setter(Border.BorderBrushProperty,BrushAt("#579CBF"),"Chrome"));
  focus.Setters.Add(new Setter(Border.BorderThicknessProperty,new Thickness(2),"Chrome"));
  ct.Triggers.Add(focus);
  var off=new Trigger{Property=UIElement.IsEnabledProperty,Value=false};off.Setters.Add(new Setter(UIElement.OpacityProperty,.45,"Chrome"));ct.Triggers.Add(off);
  return ct;
 }
 internal static Style GridHeaders(){
  var h=new Style(typeof(DataGridColumnHeader));
  h.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(8,7,9,7)));
  h.Setters.Add(new Setter(Control.BackgroundProperty,BrushAt("#E1EDF8")));
  h.Setters.Add(new Setter(Control.ForegroundProperty,BrushAt("#173B58")));
  h.Setters.Add(new Setter(Control.FontWeightProperty,FontWeights.SemiBold));
  h.Setters.Add(new Setter(Control.BorderBrushProperty,BrushAt("#C3D7E8")));
  h.Setters.Add(new Setter(Control.BorderThicknessProperty,new Thickness(0,0,1,1)));
  return h;
 }
}
