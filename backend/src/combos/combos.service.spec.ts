import { Test, TestingModule } from '@nestjs/testing';
import { CombosService } from './combos.service';
import { PrismaService } from '../prisma/prisma.service';
import { CommandsService } from '../commands/commands.service';
import { PcsService } from '../pcs/pcs.service';
import { RealtimeService } from '../realtime/realtime.service';

describe('CombosService', () => {
  let service: CombosService;

  beforeEach(async () => {
    const module: TestingModule = await Test.createTestingModule({
      providers: [
        CombosService,
        { provide: PrismaService, useValue: {} },
        { provide: CommandsService, useValue: {} },
        { provide: PcsService, useValue: {} },
        { provide: RealtimeService, useValue: {} },
      ],
    }).compile();

    service = module.get<CombosService>(CombosService);
  });

  it('should be defined', () => {
    expect(service).toBeDefined();
  });
});
