import { HubTemplateItem } from '../types';
import catalogJson from '../../public/catalog.json';

export const HUB_TEMPLATES: HubTemplateItem[] = catalogJson.items as HubTemplateItem[];
