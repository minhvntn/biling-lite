import { Type } from 'class-transformer';
import {
  IsBoolean,
  IsIn,
  IsInt,
  IsOptional,
  IsString,
  Max,
  MaxLength,
  Min,
} from 'class-validator';

export class SetClientRuntimeSettingsDto {
  @IsOptional()
  @IsInt()
  @Min(0)
  @Max(20)
  readyAutoShutdownMinutes?: number;

  @IsOptional()
  @IsString()
  @IsIn(['none', 'image', 'video'])
  lockScreenBackgroundMode?: string;

  @IsOptional()
  @IsString()
  @MaxLength(2048)
  lockScreenBackgroundUrl?: string;

  @IsOptional()
  @Type(() => Boolean)
  @IsBoolean()
  allowMemberWithdraw?: boolean;

  @IsOptional()
  @Type(() => Boolean)
  @IsBoolean()
  allowMemberTopupRequest?: boolean;

  @IsOptional()
  @Type(() => Boolean)
  @IsBoolean()
  autoApproveMemberTopup?: boolean;

  @IsOptional()
  @Type(() => Boolean)
  @IsBoolean()
  allowClientSelfRegister?: boolean;

  @IsOptional()
  @Type(() => Boolean)
  @IsBoolean()
  allowClientSystemTab?: boolean;

  @IsOptional()
  @Type(() => Number)
  @IsInt()
  @Min(1)
  @Max(3600)
  lockScreenIntervalSeconds?: number;

  @IsOptional()
  @Type(() => Number)
  @IsInt()
  @Min(0)
  @Max(3600)
  autoCollapseIntervalSeconds?: number;

  @IsOptional()
  @IsString()
  @MaxLength(2048)
  gameLauncherPath?: string;

  @IsOptional()
  @IsString()
  @MaxLength(50)
  vietQrBankId?: string;

  @IsOptional()
  @IsString()
  @MaxLength(100)
  vietQrAccountNo?: string;

  @IsOptional()
  @IsString()
  @MaxLength(150)
  vietQrAccountName?: string;

  @IsOptional()
  @Type(() => Number)
  @IsInt()
  @Min(1000)
  @Max(100000000)
  maxMemberTopupAmount?: number;

  @IsOptional()
  @Type(() => Boolean)
  @IsBoolean()
  vpnEnabled?: boolean;

  @IsOptional()
  @IsString()
  @MaxLength(2048)
  vpnLocalInstallerPath?: string;

  @IsOptional()
  @IsString()
  @MaxLength(2048)
  vpnDownloadUrl?: string;

  @IsOptional()
  @Type(() => Boolean)
  @IsBoolean()
  desktopWallpaperEnabled?: boolean;

  @IsOptional()
  @IsString()
  @MaxLength(2048)
  desktopWallpaperUrl?: string;

  @IsOptional()
  @IsIn(['fill', 'fit', 'stretch'])
  desktopWallpaperStyle?: 'fill' | 'fit' | 'stretch';

  @IsOptional()
  @Type(() => Boolean)
  @IsBoolean()
  ramCleanerEnabled?: boolean;

  @IsOptional()
  @Type(() => Boolean)
  @IsBoolean()
  autoCleanRamOnLock?: boolean;

  @IsOptional()
  @Type(() => Boolean)
  @IsBoolean()
  lockScreenAnnouncementEnabled?: boolean;

  @IsOptional()
  @IsString()
  @MaxLength(500)
  lockScreenAnnouncementTitle?: string;

  @IsOptional()
  @IsString()
  @MaxLength(500)
  lockScreenAnnouncementSubtitle?: string;

  @IsOptional()
  @IsString()
  @MaxLength(2000)
  lockScreenAnnouncementContent?: string;

  @IsOptional()
  @Type(() => Number)
  @IsInt()
  @Min(12)
  @Max(72)
  lockScreenAnnouncementTitleSize?: number;

  @IsOptional()
  @Type(() => Number)
  @IsInt()
  @Min(10)
  @Max(36)
  lockScreenAnnouncementContentSize?: number;

  @IsOptional()
  @IsString()
  @MaxLength(50)
  lockScreenAnnouncementTitleColor?: string;

  @IsOptional()
  @IsString()
  @MaxLength(50)
  lockScreenAnnouncementSubtitleColor?: string;

  @IsOptional()
  @IsString()
  @MaxLength(50)
  lockScreenAnnouncementShadowMode?: string;

  @IsOptional()
  @Type(() => Boolean)
  @IsBoolean()
  lockScreenTopLeftEnabled?: boolean;

  @IsOptional()
  @IsString()
  @MaxLength(1000)
  lockScreenTopLeftText?: string;

  @IsOptional()
  @Type(() => Number)
  @IsInt()
  @Min(10)
  @Max(60)
  lockScreenTopLeftFontSize?: number;

  @IsOptional()
  @IsString()
  @MaxLength(50)
  lockScreenTopLeftColor?: string;

  @IsOptional()
  @Type(() => Boolean)
  @IsBoolean()
  lockScreenBottomLeftEnabled?: boolean;

  @IsOptional()
  @IsString()
  @MaxLength(1000)
  lockScreenBottomLeftText?: string;

  @IsOptional()
  @Type(() => Number)
  @IsInt()
  @Min(10)
  @Max(60)
  lockScreenBottomLeftFontSize?: number;

  @IsOptional()
  @IsString()
  @MaxLength(50)
  lockScreenBottomLeftColor?: string;
}
