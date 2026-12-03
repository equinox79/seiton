using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Seiton.Views;

/// <summary>列見出しの端に付ける、幅を変えるつまみ。カーソルを左右の矢印にする。</summary>
internal sealed class ColumnGrip : Grid
{
    public ColumnGrip()
    {
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent); // 透明でも当たり判定を持たせる
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
    }
}
