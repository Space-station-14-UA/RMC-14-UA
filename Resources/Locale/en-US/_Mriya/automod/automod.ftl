# Причини порушень
mriya-automod-reason-slurs = Образи та мова ворожнечі заборонені правилами сервера.
mriya-automod-reason-ads = Реклама інших серверів заборонена.

# Гравцю
mriya-automod-window-accept = Зрозуміло
mriya-automod-notice-title = Попередження автомода
mriya-automod-notice-text =
    Ви написали: "{ $message }"

    Чому це порушення: { $reason }

    Це попередження. Якщо ви продовжите, отримаєте мут, а потім бан.
mriya-automod-mute-title = Вас замучено
mriya-automod-mute-text =
    Ви написали: "{ $message }"

    Чому це порушення: { $reason }

    { $minutes ->
        [0] Ви не можете писати в IC та OOC, доки мут не зніме адміністратор.
       *[other] Ви не можете писати в IC та OOC. Тривалість у хвилинах: { $minutes }.
    } Наступне порушення - бан.
mriya-automod-violation = Автомод зафіксував порушення: { $reason } Зупиніться, інакше покарання буде суворішим.
mriya-automod-muted = Вас замучено автомодом.
mriya-automod-muted-emote = відкриває рота, але не може вимовити ні слова.
mriya-automod-ban-reason = Автомод: { $reason } Повідомлення: "{ $message }"

# Адміністрації
mriya-automod-punishment-notice = попередження
mriya-automod-punishment-mute = мут
mriya-automod-punishment-banshort = короткий бан
mriya-automod-punishment-banmedium = середній бан
mriya-automod-punishment-banlong = довгий бан
mriya-automod-admin-violation = Автомод: { $player } порушує { $rule } ("{ $match }"{ $bypass ->
        [true] , обхід фільтра
       *[false] { "" }
    }). Покарання: { $punishment }{ $instant ->
        [true] { "" }
       *[false] {" "}через { $delay } с
    }.
mriya-automod-admin-punished = Автомод: { $player } отримує покарання: { $punishment }.
mriya-automod-discord-name = Автомод

cmd-mriyaautomodreset-desc = Скидає порушення, мут та відкладене покарання автомода. Бан не знімає.
cmd-mriyaautomodreset-help = Використання: mriyaautomodreset <гравець>
cmd-mriyaautomodreset-not-found = Гравця { $player } не знайдено.
cmd-mriyaautomodreset-done = Автомод скинуто для { $player }.
cmd-mriyaautomodreset-clean = { $player } не має порушень.
