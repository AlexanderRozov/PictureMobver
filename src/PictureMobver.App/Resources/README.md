# Новый язык
1. Скопируйте Strings.resx в Strings.<код>.resx (например, Strings.de.resx).
2. Откройте в Visual Studio и переведите значения; имена ключей не меняйте.
3. Пересоберите проект. Править код не нужно.

# Новая строка
Добавьте ключ в Strings.resx (Access Modifier: Public) и в переводы.
XAML: Text="{x:Static r:Strings.Ключ}"; C#: Strings.Ключ.
