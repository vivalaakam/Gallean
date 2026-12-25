using System;
using System.Collections.Generic;
using System.Text;

namespace Gallean.Client;

/// <summary>
/// Утилита для форматирования объектов игры для отправки внешним агентам.
/// Используется как ExternalPlayers, так и ExternalDetails для обеспечения
/// консистентного форматирования текста во всем коде.
/// </summary>
internal static class ExternalFormatter
{
    /// <summary>Максимальное количество символов в inspect карточке.</summary>
    private const int MaxCardChars = 4096;

    /// <summary>Максимальное количество символов для названия стека.</summary>
    private const int MaxStackNameChars = 100;

    /// <summary>Форматирует стек с информацией о его юнитах.</summary>
    /// <param name="stack">Стек для форматирования.</param>
    /// <param name="act">Текущее состояние игры (может использоваться для контекста).</param>
    /// <returns>Форматированная строка описания стека.</returns>
    public static string FormatStack(ExternalStack stack, ExternalAct? act = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Stack {stack.Id}");
        
        if (!string.IsNullOrEmpty(stack.Owner.ToString()))
        {
            sb.AppendLine($"Owner: Player {stack.Owner}");
        }

        sb.AppendLine($"Position: ({stack.X}, {stack.Y})");
        sb.AppendLine($"Movement: {stack.Movement}");
        
        if (stack.Units.Count > 0)
        {
            sb.AppendLine($"Units ({stack.Units.Count}):");
            foreach (var unit in stack.Units)
            {
                sb.AppendLine($"  - {FormatUnit(unit)}");
            }
        }

        return LimitText(sb.ToString(), MaxCardChars);
    }

    /// <summary>Форматирует юнита с его параметрами.</summary>
    /// <param name="unit">Юнит для форматирования.</param>
    /// <returns>Одна строка с описанием юнита.</returns>
    public static string FormatUnit(ExternalUnit unit)
    {
        if (unit == null)
            return "Unknown Unit";

        var hp = unit.MaxHp > 0 ? $"{unit.Hp}/{unit.MaxHp}" : unit.Hp.ToString();
        return $"{unit.Definition} L{unit.Level} HP{hp}";
    }

    /// <summary>Форматирует город с информацией о гарнизоне.</summary>
    /// <param name="city">Город для форматирования.</param>
    /// <returns>Форматированная строка описания города.</returns>
    public static string FormatCity(ExternalCity city)
    {
        if (city == null)
            return "Unknown City";

        var sb = new StringBuilder();
        sb.AppendLine($"City: {city.Name}");
        sb.AppendLine($"Owner: Player {city.Owner}");
        sb.AppendLine($"Position: ({city.X}, {city.Y})");
        
        if (city.Units.Count > 0)
        {
            sb.AppendLine($"Garrison ({city.Units.Count} units):");
            foreach (var unit in city.Units)
            {
                sb.AppendLine($"  - {FormatUnit(unit)}");
            }
        }

        return LimitText(sb.ToString(), MaxCardChars);
    }

    /// <summary>Форматирует предмет.</summary>
    /// <param name="itemName">Название предмета.</param>
    /// <returns>Форматированное название предмета.</returns>
    public static string FormatItem(string itemName)
    {
        if (string.IsNullOrEmpty(itemName))
            return string.Empty;

        return LimitText(itemName, MaxStackNameChars);
    }

    /// <summary>
    /// Ограничивает текст максимальной длиной, добавляя многоточие если нужно.
    /// </summary>
    /// <param name="text">Исходный текст.</param>
    /// <param name="maxChars">Максимальное количество символов.</param>
    /// <returns>Ограниченный текст.</returns>
    public static string LimitText(string text, int maxChars)
    {
        if (string.IsNullOrEmpty(text))
            return text;

        if (text.Length <= maxChars)
            return text;

        // Оставляем место для "…"
        return text[..Math.Min(maxChars - 1, text.Length)] + "…";
    }

    /// <summary>Форматирует описание эффекта или способности.</summary>
    /// <param name="effectName">Название эффекта.</param>
    /// <returns>Форматированное описание эффекта.</returns>
    public static string DescribeEffect(string effectName)
    {
        if (string.IsNullOrEmpty(effectName))
            return string.Empty;

        return LimitText(effectName, MaxStackNameChars);
    }

    /// <summary>Форматирует список строк в единую строку с заданным разделителем.</summary>
    /// <param name="items">Список элементов для форматирования.</param>
    /// <param name="separator">Разделитель между элементами.</param>
    /// <param name="maxLength">Максимальная длина результирующей строки.</param>
    /// <returns>Форматированная строка.</returns>
    public static string JoinItems(IEnumerable<string> items, string separator = ", ", int maxLength = MaxStackNameChars)
    {
        if (items == null)
            return string.Empty;

        var result = string.Join(separator, items);
        return LimitText(result, maxLength);
    }

    /// <summary>Форматирует координаты позиции.</summary>
    /// <param name="x">X координата.</param>
    /// <param name="y">Y координата.</param>
    /// <returns>Строка формата (X, Y).</returns>
    public static string FormatPosition(int x, int y) => $"({x}, {y})";

    /// <summary>Форматирует процент значения.</summary>
    /// <param name="value">Значение (0-100).</param>
    /// <returns>Строка с процентом.</returns>
    public static string FormatPercent(int value) => $"{Math.Clamp(value, 0, 100)}%";

    /// <summary>Форматирует уровень с префиксом.</summary>
    /// <param name="level">Уровень.</param>
    /// <returns>Строка формата L{level}.</returns>
    public static string FormatLevel(int level) => $"L{Math.Max(0, level)}";
}
