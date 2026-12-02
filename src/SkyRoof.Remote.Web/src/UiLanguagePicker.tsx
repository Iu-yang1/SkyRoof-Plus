import { setUiLanguage, uiText, useUiLanguage } from './ui-language';

export function UiLanguagePicker() {
  const language = useUiLanguage();
  return <label className="ui-language-picker">{uiText('Language')}
    <select aria-label="Language / 语言" value={language}
      onChange={event => setUiLanguage(event.target.value === 'zh-CN' ? 'zh-CN' : 'en')}>
      <option value="en">English</option>
      <option value="zh-CN">简体中文</option>
    </select>
  </label>;
}
